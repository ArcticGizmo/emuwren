using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace Emuwren.Core.Processes;

/// <summary>How an elevated run ended.</summary>
public enum ElevationOutcome
{
    /// <summary>The elevated process ran to completion (check <see cref="ElevationResult.ExitCode"/>).</summary>
    Completed,

    /// <summary>The user dismissed the UAC prompt. Not an error — they changed their mind.</summary>
    Declined,

    /// <summary>The process couldn't be started at all.</summary>
    Failed,
}

/// <param name="Outcome">What happened.</param>
/// <param name="ExitCode">The elevated process's exit code, or -1 when it never ran.</param>
/// <param name="Error">Why it failed, when <see cref="Outcome"/> is <see cref="ElevationOutcome.Failed"/>.</param>
public sealed record ElevationResult(ElevationOutcome Outcome, int ExitCode, string? Error = null)
{
    /// <summary>Ran and exited zero.</summary>
    public bool Succeeded => Outcome == ElevationOutcome.Completed && ExitCode == 0;
}

/// <summary>
/// Runs a process elevated, through the UAC prompt.
/// </summary>
/// <remarks>
/// Separate from <see cref="IProcessRunner"/> because the two can't be the same thing: elevation requires
/// <c>UseShellExecute = true</c>, and that makes output redirection impossible. So an elevated call gives
/// you an exit code and nothing else — which is why every caller here verifies the effect afterwards by
/// reading state back, rather than parsing what the tool said.
/// </remarks>
public interface IElevationRunner
{
    /// <summary>
    /// Run <paramref name="executable"/> elevated. Blocks until it exits. Never throws for a declined
    /// prompt — that comes back as <see cref="ElevationOutcome.Declined"/>.
    /// </summary>
    ElevationResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default);
}

/// <summary>Windows <see cref="IElevationRunner"/> via ShellExecute's <c>runas</c> verb.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsElevationRunner : IElevationRunner
{
    /// <summary>The Win32 error ShellExecute reports when the user dismisses the UAC prompt.</summary>
    const int ErrorCancelled = 1223;

    public ElevationResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            // Both required for elevation, and together they rule out capturing any output.
            UseShellExecute = true,
            Verb = "runas",
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in arguments)
            psi.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
                return new ElevationResult(ElevationOutcome.Failed, -1, "The elevated process didn't start.");

            process.WaitForExitAsync(cancellationToken).GetAwaiter().GetResult();
            return new ElevationResult(ElevationOutcome.Completed, process.ExitCode);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            // Saying no to UAC is a legitimate answer, not a failure to report as one.
            return new ElevationResult(ElevationOutcome.Declined, -1);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ElevationResult(ElevationOutcome.Failed, -1, ex.Message);
        }
    }
}
