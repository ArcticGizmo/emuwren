using Emuwren.Core.Processes;

namespace Emuwren.Core.Emulator;

/// <summary>Whether the adb server is up, and what's running it.</summary>
/// <param name="Processes">The <c>adb</c> processes found. More than one means a second copy of adb from a
/// different SDK has taken the port, which is worth showing.</param>
public sealed record AdbServerStatus(IReadOnlyList<RunningProcess> Processes)
{
    public static readonly AdbServerStatus Stopped = new([]);

    public bool Running => Processes.Count > 0;

    /// <summary>"adb (48512)", or a list when there's more than one.</summary>
    public string Describe => string.Join(", ", Processes.Select(p => p.Describe));

    /// <summary>Where the running adb was launched from — the SDK it belongs to.</summary>
    public IReadOnlyList<string> Paths =>
        Processes.Select(p => p.ExecutablePath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

/// <summary>What stopping the server achieved.</summary>
/// <param name="Stopped">Nothing named adb is running any more.</param>
/// <param name="Forced">A polite <c>kill-server</c> wasn't enough and the process had to be terminated.</param>
/// <param name="Message">A user-facing sentence.</param>
/// <param name="Survivors">Processes still running, when <paramref name="Stopped"/> is false.</param>
public sealed record AdbStopResult(
    bool Stopped, bool Forced, string Message, IReadOnlyList<RunningProcess> Survivors);

/// <summary>What stopping the running emulators achieved. The emulator equivalent of <see cref="AdbStopResult"/>,
/// minus <c>Forced</c> — there is no polite route, so every stop is a forced one.</summary>
/// <param name="Stopped">No emulator process is running out of the SDK any more.</param>
/// <param name="Message">A user-facing sentence.</param>
/// <param name="Survivors">Emulator processes still running, when <paramref name="Stopped"/> is false.</param>
public sealed record EmulatorStopResult(
    bool Stopped, string Message, IReadOnlyList<RunningProcess> Survivors);

/// <summary>
/// Checks and stops the adb server.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> <c>adb</c> runs a background server, and <i>almost every adb command starts it
/// implicitly</i> — including <c>adb devices</c>. So merely asking "what devices are connected?" leaves a
/// running <c>adb.exe</c> behind, launched out of <c>platform-tools</c> inside the SDK. Deleting the SDK then
/// fails on locked files, and the cause looks like nothing the user did. This was observed on the
/// development machine: <c>emuwren doctor</c> left adb listening on 5037 out of the very directory teardown
/// was about to remove.
/// </para>
/// <para>
/// <b>Status is read from the process list, never by running adb.</b> Asking adb whether it's running would
/// start it, which is the exact bug this guards against.
/// </para>
/// </remarks>
public sealed class AdbServerGuard(IProcessRunner runner, SdkTools tools, IProcessInspector processes)
{
    /// <summary>The process name adb runs under.</summary>
    public const string ProcessName = "adb";

    /// <summary>adb's fixed server port, quoted in messages because it's what a port-conflict error shows.</summary>
    public const int ServerPort = 5037;

    /// <summary>
    /// Is the server running? Read from the process list, so calling this <b>never</b> starts it.
    /// </summary>
    public AdbServerStatus Status() => new(processes.ByName(ProcessName));

    /// <summary>
    /// Stop the server: <c>adb kill-server</c> first, and if anything survives, terminate it.
    /// </summary>
    /// <remarks>
    /// The escalation is deliberate. <c>kill-server</c> is the supported way and is enough almost always, but
    /// it only asks the server nicely — and a tool that restarts adb (Android Studio being the usual
    /// culprit) can leave one running. Since the whole point is to unlock files that are about to be deleted,
    /// a surviving adb gets terminated rather than quietly ignored, and the result says which happened.
    /// </remarks>
    public AdbStopResult Stop(Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        var before = Status();
        if (!before.Running)
            return new AdbStopResult(true, false, "The adb server wasn't running.", []);

        // The polite route, when we have an adb to ask. If adb.exe is missing (the SDK is half-deleted, say)
        // skip straight to terminating — there's no tool left to ask nicely with.
        if (tools.AdbPath is { } adb)
        {
            try
            {
                runner.Run(adb, ["kill-server"], workingDirectory: null, cancellationToken, onOutput);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                onOutput?.Invoke($"kill-server failed: {ex.Message}");
            }
        }

        if (!Status().Running)
            return new AdbStopResult(true, false, "Stopped the adb server.", []);

        // Still up. Terminate what's left — these are processes we've identified as adb, and the caller is
        // about to delete the directory they're running from.
        var stubborn = Status().Processes;
        foreach (var process in stubborn)
        {
            onOutput?.Invoke($"adb ({process.Id}) survived kill-server; terminating it.");
            processes.Terminate(process.Id);
        }

        var after = Status();
        if (!after.Running)
            return new AdbStopResult(true, true,
                "Stopped the adb server (it had to be terminated — kill-server wasn't enough).", []);

        return new AdbStopResult(false, true,
            $"The adb server is still running as {after.Describe}. Something keeps restarting it — " +
            "Android Studio usually does. Close it and try again.",
            after.Processes);
    }

    /// <summary>
    /// Processes that would block deleting <paramref name="roots"/>, because their executable lives inside
    /// one of them.
    /// </summary>
    public IReadOnlyList<RunningProcess> HoldersOf(IEnumerable<string> roots) => processes.UnderAnyOf(roots);

    /// <summary>
    /// The reverse lookup: processes actually holding a handle to any of <paramref name="filePaths"/>,
    /// whatever they are — the precise answer to "what's locking this?", used to name the real culprit rather
    /// than guess from where an executable lives.
    /// </summary>
    public IReadOnlyList<RunningProcess> HoldersOfFiles(IEnumerable<string> filePaths)
        => processes.HoldersOfFiles(filePaths);

    /// <summary>Force-end one process by id. Returns false if it couldn't be ended or was already gone.</summary>
    public bool Terminate(int id) => processes.Terminate(id);

    /// <summary>The SDK's emulator directory, where <c>emulator.exe</c> and the <c>qemu-system-*</c> binaries
    /// it launches live. Null when the emulator package isn't installed.</summary>
    string? EmulatorDirectory =>
        tools.EmulatorPath is { } exe ? Path.GetDirectoryName(exe) : null;

    /// <summary>
    /// Emulator processes running out of the SDK — the <c>emulator.exe</c> launcher and the
    /// <c>qemu-system-*</c> VM it starts. Read from the process list, so this <b>never</b> starts adb or the
    /// emulator, the same rule <see cref="Status"/> follows.
    /// </summary>
    /// <remarks>
    /// A live emulator here holds its AVD's disk images open — <c>pstore.bin</c>, <c>userdata-qemu.img</c> and
    /// the rest — <i>and</i> the SDK's own emulator binaries. That's what makes "Delete every virtual device"
    /// and "Delete the SDK" fail with an access-denied on a file the user never chose. Detection is by
    /// executable location (same best-effort basis as <see cref="HoldersOf"/>): it catches an emulator started
    /// from this SDK, but not one from a different SDK, whose files it can't know.
    /// </remarks>
    public IReadOnlyList<RunningProcess> RunningEmulators()
        => EmulatorDirectory is { } dir ? processes.UnderAnyOf([dir]) : [];

    /// <summary>
    /// Force-stop every running emulator by terminating its process tree, then re-check and report what — if
    /// anything — survived.
    /// </summary>
    /// <remarks>
    /// There is deliberately no polite route the way <see cref="Stop"/> has one. The graceful stop
    /// (<c>emulator stop &lt;serial&gt;</c>) needs the adb server, which teardown takes down first, and the
    /// device is about to be deleted anyway — so this pulls the plug rather than asking. A process that won't
    /// die is reported by name, exactly as a stubborn adb server is, so the user knows what to close by hand.
    /// </remarks>
    public EmulatorStopResult StopEmulators(Action<string>? onOutput = null)
    {
        var running = RunningEmulators();
        if (running.Count == 0)
            return new EmulatorStopResult(true, "No emulator was running.", []);

        foreach (var process in running)
        {
            onOutput?.Invoke($"Terminating {process.Describe}.");
            processes.Terminate(process.Id);
        }

        var survivors = RunningEmulators();
        if (survivors.Count == 0)
            return new EmulatorStopResult(true,
                $"Stopped {running.Count} running emulator{(running.Count == 1 ? "" : "s")}.", []);

        var names = string.Join(", ", survivors.Select(p => p.Describe));
        return new EmulatorStopResult(false,
            $"Couldn't stop {names}. Close {(survivors.Count == 1 ? "it" : "them")} by hand and try again.",
            survivors);
    }
}
