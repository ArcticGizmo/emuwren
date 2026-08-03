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

But the surface is **thin** — `create` takes only a profile name (six generic ones: `small`/`medium`
phone, `medium` tablet, three desktops), with nothing for the system image, API level, ABI, skin, name,
RAM, resolution, cores, logcat, or device state. It also can't be asked to build a second AVD from the
same profile without a name collision. There is no `avdmanager`/`sdkmanager` to fall back on either — the
whole app exists *because* the user is on the new `android` CLI, and `cmdline-tools` need not be installed.
So the richer creation Emuwren offers is **synthesised directly** (see §2.3): Emuwren writes the AVD's two
files itself. Lifecycle (start/stop/remove) still goes through `android emulator`.

### 1.6 Environment: write user scope, but **read both**

`ANDROID_HOME` and the `PATH` entry are written at **user** scope (`HKCU\Environment`). No elevation,
no UAC prompt, no helper process. `Environment.SetEnvironmentVariable(…, EnvironmentVariableTarget.User)`
already broadcasts `WM_SETTINGCHANGE` so new processes pick it up.

**Reading is a different question, and getting it wrong was a real bug.** On the development machine
`ANDROID_HOME` is set in **`HKLM`** (machine scope, by an Android Studio install) and `HKCU` has nothing
at all. A first cut that read only user scope reported "ANDROID_HOME: not set" while every other tool on
the machine resolved it perfectly well. So reads take the **effective** value — user shadowing machine —
and carry the scope with them, because the scope changes what Emuwren can honestly offer:

| Situation | What Emuwren says |
| --- | --- |
| Set at user scope | Fine, and "Change…" edits it |
| Set machine-wide | Fine, noting a change would *add a user override*, not edit the original |
| Not set anywhere | A problem, with the CLI's own SDK path pre-filled |

The same applies to the `PATH` entry: the machine `PATH` is checked too, so a machine-wide
`platform-tools` isn't mistaken for a missing one and duplicated at user scope. Machine values are never
written — that would need elevation.

**The `PATH` trap:** `Environment.GetEnvironmentVariable("Path", User)` returns the string with `%VARS%`
already **expanded**. Reading `PATH` that way and writing it back would bake every other app's
`%SOMETHING%` entry into a literal path — a silent, hard-to-diagnose corruption of the user's
environment. So `PATH` is read and written **through the registry directly**:

```csharp
key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames)
key.SetValue("Path", updated, RegistryValueKind.ExpandString)
```

and the entry we add is the literal, unexpanded `%ANDROID_HOME%\platform-tools`, so it keeps tracking
`ANDROID_HOME` if that later moves. A registry write doesn't broadcast, so `WM_SETTINGCHANGE` is sent by
hand via `SendMessageTimeout`.

One more thing real PATHs turn out to contain: **duplicates**. This machine's user `PATH` lists
`.dotnet\tools` three times. Every edit therefore adds or removes exactly one entry and leaves the rest
of the string byte-for-byte alone — tidying somebody's `PATH` uninvited is how you break their machine.

### 1.7 The CLI is a launcher, not the tool

`android.exe` is ~small; the real payload is a bundled JRE plus a 50 MB `main.jar` under
`%USERPROFILE%\.android\cli\bundles\<hash>\`. That's why `android info` reports both `version` and
`launcher_version`, and why they can disagree after `android update` — the payload moves, the installed
launcher doesn't. Emuwren shows that as a warning rather than an error, because it's harmless.

winget installs the CLI as a **portable**: a bare `android.exe` in
`%LOCALAPPDATA%\Microsoft\WinGet\Packages\Google.AndroidCLI_<source>_<hash>\`, with that directory added
to the user `PATH`. The trailing hash is winget's, so discovery globs the folder rather than hardcoding it.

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

- **`android emulator`** — start (`--cold`), stop, remove. **Not** create: its create is profile-only
  (§1.5), so Emuwren synthesises AVDs itself instead (see below).
- **AVD synthesis** — creation writes the `<name>.ini` pointer and a complete `config.ini` directly
  (`AvdStore.Create`, from an `AvdBlueprint`), seeded from a curated `DeviceProfile` (form factor) and an
  installed `SystemImage` (chosen from `SystemImageStore`, a disk scan of `system-images`), with resource
  and arbitrary-key overrides layered on. No tool is shelled out; success is judged by reading the AVD
  back, not by an exit code. This is the symmetric write to the disk-authoritative read `AvdStore` already
  did, and it's what makes "pick the image, form factor, resources, and any `config.ini` key" possible.
- **`%ANDROID_HOME%\platform-tools\adb.exe`** — `devices -l`, `logcat`, `shell`, `emu avd name`,
  screenshots (`exec-out screencap`).
- **`%ANDROID_HOME%\emulator\emulator.exe`** — `-list-avds`, `-avd <n> -wipe-data`, advanced launch flags.
- **`%USERPROFILE%\.android\avd\<name>.avd\config.ini`** — read/write RAM, heap, cores, resolution,
  density, GPU mode. Plain `key=value`; edited only while the AVD is stopped, with the original backed up.

Every one of these is behind an interface so the whole emulator surface is testable without an SDK.

### 2.4 App layout

Left nav, mirroring sprig's shell (chromeless nav buttons, active-state border, count badges):

```
Home                     guided setup flow
── Manage ──                 (hidden until platform-tools + emulator are installed)
SDK                      package manager
── Run ──
Emulators                AVD list + detail
                         (bottom) Settings, About
```

**Home** is a guided, dependency-ordered setup flow (`Emuwren.Core/Setup/`, `SetupService` →
`SetupPlanBuilder` → `SetupPlan`), built on top of the same doctor checks: a numbered list of steps — Java,
install the CLI, install `platform-tools` + `emulator`, add a starter system image, set `ANDROID_HOME`, put
`platform-tools` on the `PATH` — each knowing whether it's Done, is the next thing to do, is Blocked by an
earlier step, or is Hidden (the system-image step vanishes once one is installed). Every doctor check the
flat dashboard used to show is folded beneath the step that owns it, so nothing is lost.

Two things this shape forces:

- **The SDK manager is hidden from the nav until `platform-tools` and the `emulator` are installed.** The
  full 600-package catalogue is noise before then, and Home installs the two essentials for you. The nav
  rebuilds live off the setup flow (`MainWindowViewModel.RebuildNav`), so it appears the moment they land.
- **Step detection falls back to the CLI's own SDK path.** The flow installs packages (steps 3–4) *before*
  it asks the user to set `ANDROID_HOME` (step 5), so detection can't require `ANDROID_HOME` — that would be
  circular. When `ANDROID_HOME` isn't set, `SetupService` probes the SDK path the CLI itself reports
  (`DoctorReport.SuggestedAndroidHome`), which is where the CLI puts what it installs.

The starter system image (step 4) is chosen in a small modal: the user picks an API level and Emuwren
installs the `google_apis`/`x86_64` image, its platform and the newest build-tools (`RecommendedImage`,
resolved from the catalogue).

Shared with sprig: `ViewLocator`, `PageViewModel`, `Navigator`, `OperationProgressViewModel` /
`OperationStepViewModel` (the streaming checklist — reused verbatim for SDK installs, which are long and
chatty), `ChangelogWindow`, `UpdateChecker`, `HeadlessRenderer`.

---

## 3. Milestones

Each milestone ends at a committed, building, testable state. Steps needing your eyes — because they
mutate your real environment or download gigabytes — are flagged 🔍.

### M0 — Skeleton, theme, packaging rails ✅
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

### M1 — CLI detection, install, and the environment ✅
*Goal: Home truthfully reports the CLI and the environment, and can fix both.*

> **Merged with M2 during implementation.** The CLI locator needs the raw user `PATH` read from the
> registry — an installer updates the stored `PATH` but never a running process's copy, so discovery has to
> re-read it to find a just-installed CLI without a restart. That put the environment editor on M1's
> critical path, and a Home page wired to only half its checks isn't worth shipping. So M1 delivers both,
> and what M2 lists below is done.

Delivered:

1. `AndroidCliLocator` — override → `PATH` → winget package (globbed) → winget shim → per-user install.
   The `PATH` wins deliberately, so Emuwren and the user's terminal always agree on which `android` is
   in play.
2. `AndroidCliRunner` + `CliNoise` — no exit-code trust, analytics/PKIX noise stripped from both the
   returned stderr and the live stream, `--sdk` passed as a global option (before the subcommand).
3. `AndroidCliInfo` — the `key: value` block, splitting on the *first* colon so drive letters survive.
4. `AndroidCliInstaller` — winget with `--exact --disable-interactivity`, falling back to Google's
   per-user `install.cmd`. Success is judged by re-running discovery, not by the installer's exit code.
5. `EnvironmentService` + `WindowsEnvironmentEditor` + `PathEntries` — scope-aware reads, user-scope
   writes, raw registry `PATH` handling, and both `PATH` edits confirmed with a full before/after preview.
6. `DoctorService` → Home: CLI, `ANDROID_HOME`, `platform-tools` on `PATH`, `adb`, plus warnings for a
   launcher/payload version mismatch and a disagreeing `ANDROID_SDK_ROOT`.
7. `emuwren doctor` — the same checks, headless, exiting with the problem count.

*Exit:* 110+ tests green; `emuwren doctor` reports this machine correctly. 🔍 **Two things still need
your verification:** the not-installed install path (can't be tested here without uninstalling your CLI),
and a real `PATH` write (the preview is implemented, but nothing has been written to your registry yet).

### M2 — Environment (`ANDROID_HOME` + `PATH`) — folded into M1
*Kept here for the record; see the note above.*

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

### M3 — SDK manager ✅
*Goal: searchable, API-level-grouped install/uninstall/update.*

Delivered as planned, with three things the real 608-line fixture forced that the plan hadn't anticipated:

- **A numeric sort key separate from the API level.** The catalogue contains `platforms/android-36.1`,
  `37.0`, `37.1` and `37.2-beta1` alongside `android-CANARY`. Treating every non-integer label as
  unsortable put `36.1` *above* `CANARY` and scattered the 37.x releases alphabetically. `ApiOrder`
  (a `double?`) plus an `ApiIsPreRelease` flag fixes the ordering; `ApiLevel` stays an `int?` for the
  cases that want a real number.
- **API grouping only where it helps.** `platforms` and `sources` hold exactly one package per API level,
  so splitting them produced 52 headers above 52 single rows — noise that pushed everything else off
  screen. The split is now decided per category from whether it actually buys grouping, computed from the
  whole catalogue so the list doesn't reorganise itself as the user types.
- **Verification by re-listing.** Install and remove are confirmed by reading the catalogue back and
  checking the installed state changed, because the exit code can't be trusted. A package the CLI claims
  to have installed but which is still merely "available" is reported as failed.

Also: a listing with no recognisable section header **throws** rather than returning an empty list. An
empty list would render as "you have no packages installed", which a user might act on.

*Exit:* 200 tests green, the page renders against the real 600-package catalogue. 🔍 **A real install
still needs your verification** — I'd rather you chose what gets downloaded onto your machine.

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

### M4 — Emulators ✅
*Goal: configure, start, and debug AVDs.*

Delivered as planned, plus one finding that decided the whole listing design:

**`emulator.exe -list-avds` returns nothing on a stock Windows machine.** It looks for AVDs under
`ANDROID_AVD_HOME` or `HOME`, and Windows sets neither — so it silently reports no virtual devices at all
on a machine that has one. Setting `ANDROID_AVD_HOME` explicitly makes it work (verified). Two consequences:

- **Listing reads `%USERPROFILE%\.android\avd` directly.** The disk is authoritative, and it yields each
  AVD's full configuration in the same pass — which no command exposes. `android emulator list` gives
  names only.
- **Every `emulator.exe` invocation is handed `ANDROID_AVD_HOME`.** `IProcessRunner` grew an
  `environment` parameter for exactly this.

The rest of the split: lifecycle through `android emulator`, device state / logs / screenshots / properties
through `adb`, hardware through each AVD's `config.ini`, wiping through `emulator.exe`.

`config.ini` edits are surgical. A real file has ~45 keys and Emuwren exposes eight; the other thirty-odd
configure cameras, sensors and the SD card, and rewriting the file from a model would throw them away and
quietly break the AVD. So `IniFile` edits lines in place, preserving order, comments, and the file's own
spelling of each key, and the original is kept as `config.ini.emuwren.bak`.

Screenshots use `adb exec-out screencap -p`, not `shell` — the shell transport translates newlines and
corrupts the PNG.

*Exit:* 318 tests green; the page reads this machine's real `medium_phone` AVD correctly. 🔍 **Starting,
wiping and logcat need your verification** — booting an emulator is heavyweight and machine-specific.

1. `EmulatorService` — `List()`, `Start(name, cold)`, `Stop(serial)`, `Remove(name)`. `start` **blocks
   until ready**, so it runs off the UI thread with live output and a cancel. **Creation was later
   replaced** (see §1.5/§2.3): `Create(profile)` drove the CLI's profile-only `emulator create`;
   `Create(AvdBlueprint)` now synthesises the AVD directly via `AvdStore.Create`, giving the user the
   system image, form factor (`DeviceProfiles`), resources, and an "any `config.ini` key" editor that the
   CLI never exposed.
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

### M6 — Teardown ✅
*Goal: reverse setup, so setup can be tested more than once.*

A **Danger** section in the nav holding one page, behind a red banner. Eight actions, each showing the
concrete thing it would destroy — with its size, where that's the deciding factor:

| Action | Reverses |
| --- | --- |
| Delete every virtual device | `emulator create` — **and the disk images**, which is unrecoverable |
| Remove `platform-tools` from PATH | the PATH fix on Home |
| Clear `ANDROID_HOME` for you | the user-scope `ANDROID_HOME` fix on Home |
| Clear `ANDROID_HOME` for everyone | a machine-wide value, **via UAC** |
| Clear `ANDROID_SDK_ROOT` | a legacy variable Emuwren never sets, but can clear |
| **Delete the SDK** | every SDK install — `%LOCALAPPDATA%\Android` plus any custom root. **7.8 GB here** |
| Uninstall the Android CLI | the winget install |
| Delete the CLI's data | `%USERPROFILE%\.android\{bin,cache,cli}` — payload and cached index |

Two gates before anything runs: at least one action ticked **and** the phrase `TEARDOWN` typed. The service
re-checks the phrase itself, so a mis-wired command can't get through.

**Machine scope, and the reversal of the user-scope-only decision.** Setting or clearing a machine-wide
`ANDROID_HOME` needs elevation, and is now supported on request — Home has a "for everyone" tick, and
teardown has its own machine-scope row. Both go through `IElevationRunner`, which shells out to the Windows
built-ins `setx /M` and `reg delete` under ShellExecute's `runas` verb.

Deliberately **not** implemented by re-launching Emuwren elevated with a special argument: that would mean
adding a mutating headless entry point, which is precisely what the teardown rule forbids. `setx` and `reg`
already exist and add no new surface to this app.

An elevated call can't capture output (ShellExecute forbids redirection), so **every machine-scope write is
verified by reading the value back**. Declining the UAC prompt is reported as a decision — "you dismissed the
prompt, nothing changed" — not as an error.

**What it still won't pretend about.** Clearing a user-scope value while a machine-scope one survives says so
rather than reporting a bare success: a teardown that silently leaves something behind is worse than one that
refuses, because the next setup test starts from a state you believe you cleared.

**Defending the deletes against locked files.** adb runs a background server, and *almost every adb command
starts it implicitly* — `adb devices` included. So inspecting the machine left an `adb.exe` running out of
`platform-tools`, inside the SDK teardown was about to delete. Observed for real: a `Delete the SDK` run
removed 7.75 GB and left exactly three files behind — `adb.exe` and the two `AdbWin*.dll`s it had loaded —
because Windows won't delete a running image or its loaded DLLs.

Four defences, all of which had to be true together:

1. **`StopAdbServer` action, ordered first.** Polite `adb kill-server`, escalating to terminating the process
   if that isn't enough — a tool that restarts adb (Android Studio, usually) can otherwise defeat it. The
   result says which happened, and names Android Studio if adb survives both.
2. **Server status is read from the process list, never by running adb.** Asking adb would start it, which
   is the bug.
3. **`AdbService.Devices(startServerIfStopped: false)`** for every inspection path, so checking what's
   running cannot create the problem it's checking for.
4. **Holder pre-flight on each destructive delete**, at inspection *and* again at run time — the two can be
   minutes apart. A blocked row names the process and PID and says to tick "Stop the adb server" too, rather
   than letting the delete fail half-way with a locked-file message about a path the user didn't choose.

Holder detection finds processes by where their *image* lives, which catches adb and the emulator. It can't
see a process holding SDK files from elsewhere (Android Studio); that would need the Restart Manager API. The
failure mode is a delete that reports which files were locked, not a silent one.

**A bug this found.** The CLI relocated its own payload mid-development, from
`.android\cli\bundles\<hash>\{jre,main.jar}` to `.android\bin\android-cli.exe` with a separate
`.android\cache`. The original single hardcoded path silently stopped matching, so a real teardown run left
~80 MB of CLI payload behind while reporting success. `TeardownPaths.CliDataCandidates` now lists all three
layouts and removes whichever exist.

Actions run in a fixed reverse-of-setup order regardless of selection order — AVDs first, while adb and the
CLI still exist to check them; the CLI last, since uninstalling it first would leave the earlier steps unable
to inspect anything. One failure doesn't stop the others, and every outcome is reported per action.

**🛑 Never automation tested.** See [CLAUDE.md](../CLAUDE.md#-the-teardown-page-must-never-be-automation-tested).
The splash radius is the developer's own machine, outside anything this repo can roll back. Tests cover it
against fakes and temp directories only; the CLI data directory is an **injected** path precisely so a
default could never resolve to the real `~/.android/cli`. There is no `emuwren teardown` verb and none may
be added — a headless way to *run* it is exactly how it would get run by accident.

`emuwren teardown-status` prints what teardown would find and **nothing else**: inspection only, with no code
path to execution. That's the read-only way to check state without opening the app.

*Exit:* 362 tests green, including a round trip that tears everything down and confirms inspection agrees
it's clean, and coverage of the declined-UAC path. Verified read-only against this machine via
`teardown-status`.

**Confirmed working in anger.** A real teardown run (by hand, as designed) removed the AVD, the `PATH`
entry and the CLI; `doctor` then correctly reported the torn-down state, and `debug.keystore` and `adbkey`
both survived. That run is also what exposed the CLI-payload path bug above.

### M5 — Polish & first release (partly done)

Done:

1. ✅ `HeadlessRenderer` — every page, both emulator tabs, the SDK page filtered to system images, the
   changelog window and the progress checklist, all to PNG.
2. ✅ Settings page: SDK channel, SDK path override, logcat buffer size, changelog toggle.
3. ✅ `README.md`, `docs/packaging.md`, and the `[Unreleased]` changelog section.

Remaining:

4. `docs/user-guide.md` — an end-to-end walkthrough.
5. A real app icon (via the `icon-prompt` skill), then add `--icon` back to `vpk pack`.
6. Tag `v0.1.0` → CI cuts the Velopack release.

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
