<h1 align="center">Emuwren</h1>

<p align="center">
 <img src="./landing-icon.png" width="150"  />
</p>

<p align="center">
<strong>A desktop front end for the Android CLI — its setup, its SDK packages, and your emulators.</strong>
</p>

<br>

Google's [Android CLI](https://developer.android.com/tools/agents/android-cli) (stable 1.0, May 2026) is
a good tool with a terse surface: package paths you have to know by heart, an SDK catalogue 600 lines
long with no grouping, and no way at all to configure or debug an emulator. Emuwren is the window over
the top of it.

- **Setup, checked and fixed** — is the CLI installed, which version, is `ANDROID_HOME` set and pointing
  at a real SDK, is `platform-tools` on your `PATH`. Each failing check has a fix button beside it.
- **A real SDK manager** — the whole catalogue, grouped by category and API level, searchable, with
  multi-select install and live download progress. Codename API levels (`android-CANARY`) included.
- **Emulators you can actually configure** — RAM, cores, resolution and GPU mode per AVD, cold boot,
  wipe data, screenshots, and a live filtered logcat. The CLI exposes none of this; Emuwren reaches
  into `adb`, `emulator.exe`, and each AVD's `config.ini` to fill the gap.
- **User-scope environment edits** — `ANDROID_HOME` and the `PATH` entry are written to `HKCU`, so
  there's no UAC prompt. The `PATH` entry is added unexpanded as `%ANDROID_HOME%\platform-tools`, and
  read back through the registry so no other app's `%VARS%` get flattened.
- **Teardown** — a Danger section that undoes all of the above, so setting things up can be tested more
  than once. Two gates before anything runs, and it tells you plainly what it *can't* undo.

## Status

Early. See **[the implementation plan](docs/implementation-plan.md)** for what's built and what's next —
it also records the [measured behaviour of the CLI](docs/implementation-plan.md#1-ground-truth), including
the parts that contradict the documentation (its exit codes are unreliable; the emulator commands do work
on Windows).

## Requirements

- Windows 10/11
- .NET 10 SDK (to build)
- The Android CLI — or let Emuwren install it for you, via winget or Google's own installer.

## Layout

| Project | What it is |
| --- | --- |
| `src/Emuwren.Core` | The engine: process running, CLI parsing, environment editing, SDK and emulator services. No UI, unit-tested. |
| `src/Emuwren.App` | The Avalonia desktop app (dark, Windows-first). |
| `tests/Emuwren.Tests` | xunit over Core and the view-models, with captured real CLI output as fixtures. |

## Docs

- **[Implementation plan](docs/implementation-plan.md)** — architecture, milestones, and the CLI's
  measured behaviour.
- **[Packaging & updates](docs/packaging.md)** — building the installer and the update flow.

## Running it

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

> There is deliberately **no** `emuwren teardown`. Teardown only runs from a click in the app, with a typed
> confirmation — see [CLAUDE.md](CLAUDE.md#-the-teardown-page-must-never-be-automation-tested).
