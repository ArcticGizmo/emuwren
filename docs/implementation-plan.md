# Emuwren — implementation plan

A Windows desktop app that manages the **Android CLI** (`android`, stable 1.0, May 2026): checks it's
installed, installs it if not, owns `ANDROID_HOME` and the user `PATH`, drives the SDK package manager,
and configures / runs / debugs emulators.

Built to the same shape as [`sprig`](../../sprig): Avalonia 12 on .NET 10, a dark theme, an OS-agnostic
`Core` engine under an MVVM `App`, Velopack packaging with tag-triggered CI, and an embedded
`CHANGELOG.md` surfaced as a "what's new" window after an update.

---

## 1. Ground truth

Everything below was measured against a real install (`1.0.15857036`, winget) on Windows 11, not taken
from the docs. Several of these findings contradict the documentation, so they drive the design.

### 1.1 Command surface

```
android [-hV] [--sdk=PARAM] [COMMAND]
  create describe docs emulator help info init layout run screen sdk skills studio update
```

The four subtrees Emuwren cares about:

| Command | Signature |
| --- | --- |
| `android info` | prints `sdk: <path>`, `version:`, `launcher_version:` |
| `android sdk list` | `[--all] [--all-versions] [--beta] [--canary] <pattern>` |
| `android sdk install` | `<package[@version]> [--beta] [--canary] [--force]` |
| `android sdk update` | `[--beta] [--canary] [--force] [<package>]` |
| `android sdk remove` | `<package>` |
| `android emulator create` | `[--list-profiles] <profile>` |
| `android emulator list` | — |
| `android emulator start` | `[--cold] <device>` — **blocks until the emulator is ready** |
| `android emulator stop` | `<device>` |
| `android emulator remove` | `<device>` |

`--sdk=<path>` overrides the SDK location per-invocation. `%USERPROFILE%\.androidrc` holds default flags.

### 1.2 Exit codes are unreliable — parse stdout instead

This is the single most important finding.

- `android sdk list` exited **9** on a completely successful run.
- The same command under output redirection exited **`0xC0000409`** (`STATUS_STACK_BUFFER_OVERRUN`).
- Every invocation writes analytics failures to stderr regardless of outcome:
  ```
  Error: Failure publishing analytics, unable to connect to server
  Error: (certificate_unknown) PKIX path building failed: sun.security.provider.certpath...
  ```

So `AndroidCliRunner` must **never** gate success on `ExitCode`, and must filter that known stderr noise
before showing any error to the user — otherwise every successful action reports a scary TLS failure.

### 1.3 `sdk list --all` output shape

608 lines on a stock SDK, in two sections, whitespace-aligned into three columns:

```
Installed packages:
  build-tools/35.0.0                          35.0.0     Android SDK Build-Tools 35
  platform-tools                              37.0.0     Android SDK Platform-Tools
  system-images/android-36/google_apis/x86_64 7.0.0      Google APIs Intel x86_64 Atom System Image
Available packages:
  add-ons/addon-google_apis-google-10         2.0.0      Google APIs
  ...
```

Splitting each row on **2-or-more** spaces yields exactly `[path, version, description]`. That rule is
load-bearing: `ndk-bundle`'s version is `22.1.7171670 (+13)` — a *single* space, so the `(+13)`
"more versions available" marker stays inside the version token instead of being mistaken for a column.

### 1.4 Package taxonomy — where the API level actually lives

There is no API-level column. It's encoded in the package **path**, and only for some categories:

| Category | Count | API level in path? |
| --- | --- | --- |
| `system-images` | 311 | yes — `system-images/android-36/google_apis/x86_64` |
| `build-tools` | 83 | no |
| `platforms` | 52 | yes — `platforms/android-36` |
| `ndk` | 44 | no |
| `sources` | 26 | yes — `sources/android-36.1` (can be minor-versioned) |
| `add-ons` | 24 | yes — `add-ons/addon-google_apis-google-10` |
| `cmdline-tools` | 23 | no |
| `cmake` | 17 | no |
| `extras` | 15 | no |
| `skiaparser` | 3 | no |
| `emulator`, `platform-tools`, `tools`, `ndk-bundle` | 1–2 | no (bare, no `/`) |
| `build` | 2 | no — `build/lightbuild/…`, `build/templates` |

**API levels are not always integers.** Real values include `android-CANARY` and
`android-UpsideDownCake`. The model therefore keeps a `string ApiLabel` for display plus an
`int? ApiLevel` for sorting, with codenames sorting above every number (they're pre-release).

`system-images` needs two more facets pulled out of the path — variant (`default`, `google_apis`,
`google_apis_playstore`, `google_apis_ps16k`, `google_apis_playstore_ps16k`) and ABI (`x86_64`,
`arm64-v8a`) — because that's what a user actually picks between.

Versions are not semver: `37.0.0-rc.1`, `30.0.15729638-rc.2`, `22.1.7171670 (+13)`. Treat as opaque
strings; never `Version.Parse` them.

### 1.5 The emulator command *does* work on Windows

The docs state "`android emulator` for Windows is currently disabled". On 1.0.15857036 it does not:
`android emulator list` returned `medium_phone`, and `create`/`start`/`stop`/`remove` all advertise
full help. The plan assumes it works and degrades gracefully if a given call fails.

But the surface is **thin** — `create` takes only a profile name, and there is nothing for RAM,
resolution, cores, logcat, or device state. Hence the decision in §2.3.

### 1.6 Environment: user scope only, and the `PATH` trap

`ANDROID_HOME` and the `PATH` entry are written at **user** scope (`HKCU\Environment`). No elevation,
no UAC prompt, no helper process. `Environment.SetEnvironmentVariable(…, EnvironmentVariableTarget.User)`
already broadcasts `WM_SETTINGCHANGE` so new processes pick it up.

**The trap:** `Environment.GetEnvironmentVariable("Path", User)` returns the string with `%VARS%`
already **expanded**. Reading `PATH` that way and writing it back would bake every other app's
`%SOMETHING%` entry into a literal path — a silent, hard-to-diagnose corruption of the user's
environment. So `PATH` is read and written **through the registry directly**:

```csharp
key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames)
key.SetValue("Path", updated, RegistryValueKind.ExpandString)
```

and the entry we add is the literal, unexpanded `%ANDROID_HOME%\platform-tools`, so it keeps tracking
`ANDROID_HOME` if that later moves.

---

## 2. Architecture

### 2.1 Projects

```
emuwren.slnx
  src/Emuwren.Core/    OS-agnostic engine, unit-tested, no Avalonia reference
  src/Emuwren.App/     Avalonia desktop head (WinExe, assembly `emuwren`)
  tests/Emuwren.Tests/ xunit over Core + App view-models
```

No CLI project — Emuwren is a GUI *over* a CLI, so a second CLI would only forward.

### 2.2 Core layout

| Area | Types |
| --- | --- |
| `Processes/` | `IProcessRunner`, `ProcessRunner`, `ProcessResult` — lifted from sprig (streaming `onOutput`) |
| `Cli/` | `AndroidCliLocator` (find `android.exe`), `AndroidCliRunner` (noise filter, no exit-code trust), `AndroidCliInfo` |
| `Cli/` | `AndroidCliInstaller` — winget first, `install.cmd` fallback |
| `Env/` | `IEnvironmentEditor`, `WindowsEnvironmentEditor` (registry, `ExpandString`), `EnvironmentReport` |
| `Sdk/` | `SdkPackage`, `SdkPackageParser`, `SdkCatalog` (grouping/search), `SdkService` (install/remove/update) |
| `Emulator/` | `AvdInfo`, `AvdConfig` (config.ini), `EmulatorService`, `AdbService`, `LogcatStream` |
| `Doctor/` | `DoctorCheck`, `DoctorReport` — the Home page's status model |
| `Settings/`, `Store/` | `EmuwrenSettings`, `FileSettingsStore`, `EmuwrenPaths`, `AppProfile`, `JsonFile` |
| `Changelog/` | `ChangelogParser` — lifted from sprig |

### 2.3 Emulator depth (decided)

Emuwren drives `android emulator` for lifecycle, and reaches into the SDK's own binaries for the
"configure and debug" half the CLI doesn't expose:

- **`android emulator`** — list, create-from-profile, start (`--cold`), stop, remove.
- **`%ANDROID_HOME%\platform-tools\adb.exe`** — `devices -l`, `logcat`, `shell`, `emu avd name`,
  screenshots (`exec-out screencap`).
- **`%ANDROID_HOME%\emulator\emulator.exe`** — `-list-avds`, `-avd <n> -wipe-data`, advanced launch flags.
- **`%USERPROFILE%\.android\avd\<name>.avd\config.ini`** — read/write RAM, heap, cores, resolution,
  density, GPU mode. Plain `key=value`; edited only while the AVD is stopped, with the original backed up.

Every one of these is behind an interface so the whole emulator surface is testable without an SDK.

### 2.4 App layout

Left nav, mirroring sprig's shell (chromeless nav buttons, active-state border, count badges):

```
Home                     status dashboard + one-click fixes
── Manage ──
SDK                      package manager
── Run ──
Emulators                AVD list + detail
                         (bottom) Settings, About
```

**Home** is the doctor: is the CLI installed and on `PATH`, what version, is `ANDROID_HOME` set and does
it point at a real SDK, is `platform-tools` on `PATH`, is `adb` reachable. Each failing check renders its
own fix button, so the four setup requirements are all satisfied from one screen.

Shared with sprig: `ViewLocator`, `PageViewModel`, `Navigator`, `OperationProgressViewModel` /
`OperationStepViewModel` (the streaming checklist — reused verbatim for SDK installs, which are long and
chatty), `ChangelogWindow`, `UpdateChecker`, `HeadlessRenderer`.

---

## 3. Milestones

Each milestone ends at a committed, building, testable state. **M0–M2 are verifiable by me; M3 onward
have steps that need your eyes** (they mutate your real environment or download gigabytes), flagged 🔍.

### M0 — Skeleton, theme, packaging rails
*Goal: an app that launches, looks like sprig, and can be released.*

1. `emuwren.slnx` + three projects; `.gitignore`, `.gitattributes`.
2. `App.axaml` with sprig's dark palette; `FluentTheme`; Inter font; `ViewLocator`.
3. `Program.cs` with `VelopackApp.Build().Run()` **first**, plus `render` and `check-update` probes.
4. `MainWindow` shell: left nav, sections, badges, update banner, `- DEV` badge.
5. `PageViewModel` / `Navigator` / `ViewModelBase`; placeholder Home, SDK, Emulators.
6. `EmuwrenPaths` (`%LOCALAPPDATA%\emuwren`, `emuwren (Dev)`), `AppProfile` (`EMUWREN_DEV`), `JsonFile`,
   settings store.
7. `CHANGELOG.md` embedded as `Emuwren.CHANGELOG.md`; `ChangelogParser` + `ChangelogWindow` +
   post-update popup; About page with version, links, manual update check.
8. `UpdateChecker` (`EMUWREN_UPDATE_FEED`, GitHub Releases default).
9. `.github/workflows/release.yml` (tag-triggered vpk); `.claude/skills/bump-version`; `docs/packaging.md`.
10. App icon (`emuwren.ico`/`.png`) — placeholder until the real icon lands.

*Exit:* `dotnet build` clean, `dotnet test` green, app launches to Home, `emuwren check-update` runs.

### M1 — CLI detection & install
*Goal: Home truthfully reports the CLI, and can install it.*

1. `AndroidCliLocator` — probe order: `ANDROID_CLI` override → `PATH` → the winget package dir
   (`%LOCALAPPDATA%\Microsoft\WinGet\Packages\Google.AndroidCLI_*\android.exe`) → the local-install dir.
   Glob the winget dir, don't hardcode the hash suffix.
2. `AndroidCliRunner` — wraps `IProcessRunner`; filters the analytics/PKIX stderr noise (§1.2); returns
   `CliOutput(StdOut, MeaningfulStdErr)`; **success is a content question**, decided per caller.
3. `AndroidCliInfo.Parse` over `android info` → SDK path, version, launcher version.
4. `AndroidCliInstaller` — `winget install --id Google.AndroidCLI --accept-source-agreements
   --accept-package-agreements`, falling back to downloading and running the official
   `install.cmd`; both streamed into the progress checklist. Re-locate afterwards.
5. `android update` wired to an "Update CLI" action.
6. Home renders: not-installed / installed-not-on-PATH / installed-and-current.

*Tests:* locator against a temp dir tree; noise filter; `info` parsing; installer command shapes via a
recording runner. No network in tests.

*Exit:* Home shows the real state on this machine. 🔍 **Install path needs verifying on a machine
without the CLI** — I can't test the not-installed branch here without uninstalling yours.

### M2 — Environment (`ANDROID_HOME` + `PATH`)
*Goal: the two env requirements, at user scope, safely.*

1. `WindowsEnvironmentEditor`:
   - `GetUserVariable` / `SetUserVariable` via `Environment.*EnvironmentVariable(User)`.
   - `ReadRawUserPath` / `WriteRawUserPath` via the registry with `DoNotExpandEnvironmentNames` +
     `RegistryValueKind.ExpandString` (§1.6).
   - `HasPathEntry` / `AddPathEntry` / `RemovePathEntry` — case-insensitive, tolerant of trailing
     slashes, and matching **both** `%ANDROID_HOME%\platform-tools` and its expanded form so we never
     add a duplicate.
2. `EnvironmentReport` — is `ANDROID_HOME` set, does it exist, does it look like an SDK
   (`platform-tools` / `platforms` / `licenses` present), is `platform-tools` on `PATH`, is
   `ANDROID_SDK_ROOT` set and disagreeing (legacy var — worth a warning).
3. Home: set `ANDROID_HOME` (default from `android info`'s SDK path, with a folder picker), add/remove
   the `PATH` entry, and a note that open terminals need restarting.
4. Guard rails: refuse to point `ANDROID_HOME` at a non-existent folder without confirmation; never
   write `PATH` if the raw read failed.

*Tests:* the whole editor against a fake registry-ish store (interface-backed) — add/remove/dedupe/
round-trip, and an explicit test that an unrelated `%VAR%` entry survives a write untouched.

*Exit:* 🔍 **Needs your verification** — this writes to your real `HKCU\Environment`. I'll add a dry-run
that prints the before/after `PATH` so you can approve it before anything is written.

### M3 — SDK manager
*Goal: searchable, API-level-grouped install/uninstall/update.*

1. `SdkPackageParser` — the two-section, 2+-space-column parse (§1.3), plus path→facet extraction
   (§1.4): category, `ApiLabel`/`ApiLevel`, variant, ABI, `(+N)` marker.
2. `SdkCatalog` — group by category, then by API level where one exists; a flat "no API level" bucket
   otherwise. Sort: codename API levels first, then descending numeric.
3. Search — substring across path + description, plus filters: installed-only, updatable-only, category,
   API level, and channel (`--beta` / `--canary`).
4. `SdkService` — `Install(paths)`, `Remove(path)`, `Update(path?)`, each streaming output into the
   progress checklist. Downloads are large and slow, so: cancellable, one operation at a time, and the
   list refreshes when it finishes.
5. Updatable detection — a package present in both sections with different versions, or carrying `(+N)`.
6. SDK page: master list (grouped, virtualised — 600+ rows) + detail pane (path, version, description,
   installed state, actions). Multi-select install.

*Tests:* parser against a **captured fixture of the real 608-line output** (committed, so the parser is
pinned to reality), taxonomy extraction incl. `android-CANARY` / `UpsideDownCake` / `sources/android-36.1`
/ `ndk-bundle (+13)`, grouping/sort order, search/filter, and command shapes via a recording runner.

*Exit:* 🔍 **Needs your verification** — I'll drive a small install (e.g. one build-tools) to prove the
streaming/refresh path, but I'd rather you pick what actually gets downloaded onto your machine.

### M4 — Emulators
*Goal: configure, start, and debug AVDs.*

1. `EmulatorService` — `List()`, `Profiles()` (`create --list-profiles`), `Create(profile)`,
   `Start(name, cold)`, `Stop(serial)`, `Remove(name)`. `start` **blocks until ready**, so it runs off
   the UI thread with live output and a cancel.
2. `AdbService` — `Devices()` (serial, state, model), `EmuAvdName(serial)` to map serial→AVD,
   `Screenshot(serial)`, `WipeData(name)`.
3. `LogcatStream` — streaming `adb logcat -v time`, with level filter (V/D/I/W/E/F), tag/text search,
   pause/clear, and a bounded ring buffer so a chatty device can't grow the process without limit.
4. `AvdConfig` — parse/write `config.ini`; expose RAM, VM heap, cores, resolution, density, GPU mode,
   with validation. Stopped-only, original backed up.
5. Emulators page: AVD list (name, profile, API, running state) + detail with three tabs —
   **Configure** (hardware), **Run** (start/stop/cold/wipe/screenshot), **Debug** (logcat + device props).

*Tests:* parsers for `emulator list`, `--list-profiles`, `adb devices -l`, logcat lines, and `config.ini`
round-trip (incl. comments and unknown keys surviving a write). Services against a recording runner.

*Exit:* 🔍 **Needs your verification** — starting an emulator is heavyweight and machine-specific.

### M5 — Polish & first release
1. `HeadlessRenderer` — every page + the changelog + progress modal to PNG, so the UI is reviewable
   without a display; wire it as a build gate like sprig's.
2. Settings page: update-channel preference (stable/beta/canary), changelog toggle, SDK path override,
   logcat buffer size.
3. `README.md` + `docs/user-guide.md`; fill `CHANGELOG.md` `v0.1.0`.
4. Real app icon (via the `icon-prompt` skill).
5. Tag `v0.1.0` → CI cuts the Velopack release.

---

## 4. Risks

| Risk | Mitigation |
| --- | --- |
| Exit codes lie (§1.2) | Never trust them; parse stdout. Pinned fixture tests. |
| Output format changes in a CLI update | All parsing isolated in `*Parser` types with fixture tests; a parse that yields zero rows surfaces as a legible "couldn't read the CLI's output" rather than an empty list pretending to be truth. |
| `PATH` corruption (§1.6) | Registry-level raw read/write + a test proving `%VAR%` entries survive. Dry-run preview before the first write. |
| `emulator` disabled on Windows in a future build | Degrade to `emulator.exe` / `avdmanager` directly; the service interface already hides which one is used. |
| Long downloads block the UI | Everything through `AppServices.RunAsync` + the streaming checklist, cancellable. |
| No code signing | Same as sprig — documented, deferred until a certificate exists. |

## 5. Decisions taken

- **Env scope: user only.** No UAC, no elevated helper. (`ANDROID_HOME` and user `PATH` are `HKCU`
  writes; elevation was never actually required for them.)
- **Emulator depth: `android` CLI + `adb` + `emulator.exe` + `config.ini`**, because the CLI alone
  exposes no configuration or debugging at all.
- **Projects: Core + App + Tests.** No CLI project.
- **Install: winget first, official `install.cmd` fallback.**
