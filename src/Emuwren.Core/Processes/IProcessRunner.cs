namespace Emuwren.Core.Processes;

/// <summary>
/// Runs external processes (the Android CLI, adb, winget) capturing stdout/stderr/exit code.
/// Arguments are passed as an array — never a shell string — so paths with spaces need no quoting
/// gymnastics. An interface so services can be unit-tested against a recording fake.
/// </summary>
public interface IProcessRunner
{
    /// <param name="onOutput">Optional sink called with each stdout/stderr line as it arrives, for
    /// callers that want to stream live output (an SDK download, a logcat tail). The full output is
    /// still captured and returned in the <see cref="ProcessResult"/> regardless.</param>
    /// <param name="environment">Extra environment variables for the child process, on top of the
    /// inherited block. Needed because <c>emulator.exe</c> finds AVDs through <c>ANDROID_AVD_HOME</c> or
    /// <c>HOME</c>, and on Windows neither is normally set — <c>emulator -list-avds</c> then silently
    /// returns nothing at all. Supplying the AVD home explicitly is the difference between the tool
    /// working and appearing to have no virtual devices. An empty value <b>removes</b> the variable from the
    /// child, so a value cleared since Emuwren started can't leak through from its launch-time block.</param>
    ProcessResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default,
        Action<string>? onOutput = null,
        IReadOnlyDictionary<string, string>? environment = null);
}
