<h1 align="center">Emuwren</h1>

<p align="center">
 <img src="./landing-icon.png" width="150"  />
</p>

<p align="center">
<strong>So lightweight you won't need Android Studio</strong>
</p>

<br>

Emuwren is a small Windows desktop app for creating, configuring and debugging Android emulators — and
for keeping the Android SDK and its `ANDROID_HOME` / `PATH` wiring in order — without installing Android
Studio. It's the window over Google's [Android CLI](https://developer.android.com/tools/agents/android-cli):
you get a real SDK manager and full emulator controls, and it fixes your setup for you.

## Install

One line in PowerShell — no admin, no Android Studio, nothing else to download first:

```powershell
irm https://raw.githubusercontent.com/ArcticGizmo/emuwren/main/install.ps1 | iex
```

That downloads the installer for the latest release, **verifies it against the published
`SHA256SUMS.txt`** (deleting it rather than running it on any mismatch), and runs it. Emuwren installs per-user to `%LocalAppData%\Emuwren` (no UAC
prompt) with Start Menu and Desktop shortcuts, then launches. Because the download comes through
PowerShell rather than a browser, it sidesteps the SmartScreen "Windows protected your PC" dialog.

From then on, updates are in-app: **About → Check for updates** downloads and installs the new version and
restarts. To uninstall, use Add/Remove Programs (or `%LocalAppData%\Emuwren\Update.exe --uninstall`).

<details>
<summary>Pin a version, or install from a fork</summary>

```powershell
# a specific version
$env:EMUWREN_VERSION = '0.1.0'; irm https://raw.githubusercontent.com/ArcticGizmo/emuwren/main/install.ps1 | iex

# a fork
$env:EMUWREN_REPO = 'you/your-fork'; irm https://raw.githubusercontent.com/ArcticGizmo/emuwren/main/install.ps1 | iex
```
</details>

> **Requirements:** 64-bit Windows 10 or 11. You don't need the Android CLI beforehand — Emuwren can
> install it for you (via winget or Google's own installer) on first run.

## What you can do with it

- **Get set up in one place, and fixed for you.** Home checks the things that usually go wrong — is the
  CLI installed and which version, is `ANDROID_HOME` set and pointing at a real SDK, is `platform-tools`
  on your `PATH` — and puts a **fix button** beside each one that's failing. No hunting through docs or
  the registry.
- **Manage the SDK like a manager, not a 600-line list.** The whole package catalogue, grouped by
  category and API level, searchable, with multi-select install and live download progress. Codename API
  levels (`android-CANARY`) included.
- **Create emulators from real device profiles.** Pick a device (phone, tablet, desktop) and an installed
  system image, and Emuwren builds the AVD — no memorising `avdmanager` package paths.
- **Configure emulators the CLI won't let you touch.** RAM, cores, resolution and GPU mode per AVD, cold
  boot, wipe data, and screenshots — reaching straight into each AVD's `config.ini`, `emulator.exe` and
  `adb` to do what the Android CLI simply doesn't expose.
- **Debug a running device live.** A filtered, follow-the-tail logcat and the device's properties, in
  their own window, so one device's logs don't block you from starting another.
- **Edit your environment without a UAC prompt.** `ANDROID_HOME` and the `PATH` entry are written to
  `HKCU`. The `PATH` entry goes in unexpanded as `%ANDROID_HOME%\platform-tools`, read back through the
  registry so no other app's `%VARS%` get flattened.
- **Undo all of it.** A Teardown page reverses setup so it can be tested more than once — with two gates
  before anything runs, and a plain account of what it *can't* undo.

## Status

Early. See **[the implementation plan](docs/implementation-plan.md)** for what's built and what's next —
it also records the [measured behaviour of the CLI](docs/implementation-plan.md#1-ground-truth), including
the parts that contradict the documentation (its exit codes are unreliable; the emulator commands do work
on Windows).

---

## Building from source

You'll need the **.NET 10 SDK**.

```sh
dotnet run --project src/Emuwren.App     # or: run.bat
dotnet test emuwren.slnx
```

Three headless commands, all **read-only** — handy for checking state without opening the app:

```sh
emuwren doctor            # the setup checks Home shows; exits with the problem count
emuwren teardown-status   # what teardown would find; exits with the count of available actions
emuwren render <dir>      # every page, both emulator tabs, the changelog and the checklist, to PNG
```

The same `doctor` report is available inside the app from **Home → Run doctor**, with a Copy button.

> There is deliberately **no** `emuwren teardown`. Teardown only runs from a click in the app, with a typed
> confirmation — see [CLAUDE.md](CLAUDE.md#-the-teardown-page-must-never-be-automation-tested).

## Layout

| Project | What it is |
| --- | --- |
| `src/Emuwren.Core` | The engine: process running, CLI parsing, environment editing, SDK and emulator services. No UI, unit-tested. |
| `src/Emuwren.App` | The Avalonia desktop app (dark, Windows-first). |
| `tests/Emuwren.Tests` | xunit over Core and the view-models, with captured real CLI output as fixtures. |

## Docs

- **[Implementation plan](docs/implementation-plan.md)** — architecture, milestones, and the CLI's
  measured behaviour.
- **[Packaging & updates](docs/packaging.md)** — building the installer, the release flow, and how
  updates work.
