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
| Clear `ANDROID_HOME` / `ANDROID_SDK_ROOT` | Real `HKCU\Environment` values. Every Android tool on the machine loses the SDK. |
| Remove the `PATH` entry | A real user `PATH` write. |
| Uninstall the Android CLI | Removes the tool the whole app depends on. |
| Delete the CLI's data | `%USERPROFILE%\.android\cli` — the bundled JRE and `main.jar`. |
| Delete all AVDs | `%USERPROFILE%\.android\avd\*` — **including emulator disk images and their user data**, which is not recoverable. |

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
`WriteRawUserPath`): production code only, driven by a real user click, never from a test or a probe.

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
