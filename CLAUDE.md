# Emuwren — working notes

A Windows desktop app that manages the Android CLI: its installation, `ANDROID_HOME` and the user `PATH`,
the SDK package catalogue, and emulators. Avalonia 12 on .NET 10, in the same shape as `../sprig`.

See **[docs/implementation-plan.md](docs/implementation-plan.md)** for the architecture and, more
importantly, §1 — the *measured* behaviour of the Android CLI, which contradicts its documentation in
several places that matter.

---

## 🛑 The Teardown page must NEVER be automation tested

`Teardown` (`Emuwren.Core/Teardown/`, `TeardownViewModel`, `TeardownView`) exists to reverse setup so both
directions can be tested by hand. Its splash radius is the **developer's own machine**, outside anything
this repo can roll back:

| Action | What it actually destroys |
| --- | --- |
| Stop the adb server | Nothing permanent — but it kills a real process, and force-terminates it if `kill-server` won't. |
| Clear `ANDROID_HOME` / `ANDROID_SDK_ROOT` (user) | Real `HKCU\Environment` values. Every Android tool on the machine loses the SDK. |
| Clear `ANDROID_HOME` (everyone) | Real `HKLM` value, **via a UAC prompt**. Affects every account on the PC. |
| Remove the `PATH` entry | A real user `PATH` write. |
| Uninstall the Android CLI | Removes the tool the whole app depends on. |
| Delete the CLI's data | `%USERPROFILE%\.android\{bin,cache,cli}` — the CLI's payload and cached index. |
| **Delete the SDK** | `%LOCALAPPDATA%\Android` and any custom SDK root — **7.8 GB on this machine**. Every platform, build-tool and system image. Recovering it means re-downloading all of it. |
| Delete all AVDs | `%USERPROFILE%\.android\avd\*` — **including emulator disk images and their user data**, which is not recoverable. |

`debug.keystore` and `adbkey` are deliberately **never** deleted (`TeardownPaths.Preserved`) — losing the
keystore means installed debug apps can't be updated, only uninstalled. Don't "tidy up" `.android` wholesale.

**Therefore:**

- **Never invoke a teardown command, service method, or view-model command from a test, from the headless
  renderer, from a script, or from a `Bash`/`PowerShell` call.** Not "with a safe subset", not "just the
  read-only bit of the flow" — the whole surface is off-limits to automation.
- **Never run `emuwren` in a way that could reach it.** There is deliberately no `emuwren teardown` CLI
  verb and none may be added: a headless entry point is exactly how this gets run by accident.
- **Tests may only cover it against fakes and temp directories** — `FakeEnvironmentEditor`,
  `TempAvdHome`, `RecordingProcessRunner`. A teardown test that touches a real path, the real registry, or
  the real `%USERPROFILE%` is a bug in the test, however green it goes.
- **Only the user runs teardown, by hand, having typed the confirmation phrase.** If verifying it would
  help, ask them to do it and report back — do not do it for them, even when they've asked for teardown
  work in general.

The same applies to anything that writes the environment (`WindowsEnvironmentEditor.SetUserVariable`,
`WriteRawUserPath`, `SetMachineVariable`): production code only, driven by a real user click, never from a
test or a probe. `SetMachineVariable` additionally raises a **UAC prompt** — never call it speculatively,
and never call it to "check whether elevation works".

**Real deletion targets are always injected, never resolved in place.** `TeardownPaths.ForThisMachine()` is
called from exactly one line — the composition root in `AppServices`. Everything else takes a
`TeardownPaths` as data, so a test physically cannot be pointed at the developer's home directory. Keep it
that way; an earlier version read `%USERPROFILE%` from a static property, which would have made a single
careless test destructive.

---

## Verifying changes safely

These are the read-only paths. Prefer them.

```sh
dotnet build emuwren.slnx
dotnet test emuwren.slnx

# Print the setup checks headlessly. Read-only — it never writes to the environment.
dotnet run --project src/Emuwren.App -- doctor

# Every page, both emulator tabs, the changelog and the progress checklist, to PNG.
dotnet run --project src/Emuwren.App -- render ./captures/render
```

The renderer builds real services and reads real machine state, but performs **no** mutating action. Keep
it that way: if a page ever needs a mutation to render interestingly, pose the view-model's state directly
rather than executing the operation.

## ⚠️ `adb devices` starts the adb server

Nearly every adb command starts the background server implicitly, `adb devices` included. So an innocent
"what's connected?" check leaves an `adb.exe` running **out of `platform-tools` inside the SDK** — which then
locks the SDK against updating or deleting. This is not hypothetical: `emuwren doctor` did it, and a later
`Delete the SDK` removed 7.75 GB but left exactly `adb.exe`, `AdbWinApi.dll` and `AdbWinUsbApi.dll` behind,
because Windows won't delete a running image or its loaded DLLs.

Consequences to preserve:

- **Server status is read from the process list, never by running adb** (`AdbServerGuard.Status`). Asking adb
  would start it.
- **`AdbService.Devices` takes `startServerIfStopped`.** Any inspection path — anything that must not have
  side effects — passes `false`. Teardown does.
- **Destructive deletes pre-flight for holders** (`AdbServerGuard.HoldersOf`) and re-check at run time, not
  just at inspection: minutes can pass, and opening Android Studio puts the lock back.
- `StopAdbServer` is ordered **first** in teardown, before any delete.

If you add a new adb call, ask whether it can run during inspection. If it can, it needs the no-start path.

## Conventions

- `Emuwren.Core` is OS-agnostic and has no Avalonia reference. Windows-specific work sits behind an
  interface (`IEnvironmentEditor`, `IFileProbe`, `IProcessRunner`) so it can be faked.
- **Never trust the Android CLI's exit code** — a successful `android sdk list` exits `9`. Decide success
  from what the command printed, and verify mutations by re-reading state.
- Every parser lives in its own type with fixture-backed tests. `tests/Emuwren.Tests/Fixtures/` holds
  captured real output; keep it, and re-capture rather than hand-editing it.
- Blocking Core calls run off the UI thread via `AppServices.RunAsync`, reporting into the
  `OperationProgressViewModel` checklist.
- Screenshots and captures go to `./captures/` — never `%TEMP%` or a scratchpad.
