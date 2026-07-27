using Emuwren.Core.Operations;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Cli;

/// <summary>Which route an install took (or would take).</summary>
public enum InstallMethod
{
    /// <summary><c>winget install --id Google.AndroidCLI</c>.</summary>
    Winget,

    /// <summary>Google's documented <c>install.cmd</c>, downloaded and run.</summary>
    OfficialScript,
}

/// <summary>What an install attempt ended up doing.</summary>
/// <param name="Method">The route that actually ran (the fallback may differ from the first choice).</param>
/// <param name="Location">Where the CLI was found afterwards — <see cref="AndroidCliLocation.Missing"/> on failure.</param>
/// <param name="Message">A user-facing sentence describing the outcome.</param>
public sealed record InstallOutcome(InstallMethod Method, AndroidCliLocation Location, string Message)
{
    public bool Succeeded => Location.Found;
}

/// <summary>
/// Installs the Android CLI. winget is tried first — it's how the tool is packaged for Windows, it puts
/// the executable on the user <c>PATH</c> for us, and it makes future upgrades somebody else's job.
/// If winget isn't present or refuses, Google's own <c>install.cmd</c> is downloaded and run as a
/// per-user (non-elevated) install.
/// </summary>
/// <remarks>
/// Neither route needs elevation: winget installs this package as a per-user portable, and the
/// <c>install.cmd</c> variant is the local one (there is a separate <c>install_admin.cmd</c> for
/// all-users, which Emuwren deliberately does not use).
/// </remarks>
/// <param name="searchContext">Where to look when verifying, evaluated <i>after</i> the install has run.
/// It must re-read the user <c>PATH</c> from the registry each time: an installer's environment change
/// never reaches an already-running process, so this process's own <c>PATH</c> is stale by definition.</param>
public sealed class AndroidCliInstaller(
    IProcessRunner runner,
    IFileProbe probe,
    AndroidCliLocator locator,
    Func<CliSearchContext> searchContext)
{
    /// <summary>Google's per-user Windows installer script.</summary>
    public const string InstallScriptUrl =
        "https://dl.google.com/android/cli/latest/windows_x86_64/install.cmd";

    /// <summary>Step ids the progress checklist reports against.</summary>
    public const string StepWinget = "install:winget";
    public const string StepDownload = "install:download";
    public const string StepScript = "install:script";
    public const string StepVerify = "install:verify";

    /// <summary>The checklist shown before an install starts, so the user sees the whole shape up front.</summary>
    public static IReadOnlyList<OperationStep> Plan() =>
    [
        new(StepWinget, "Install via winget"),
        new(StepDownload, "Download Google's installer (only if winget can't)"),
        new(StepScript, "Run Google's installer (only if winget can't)"),
        new(StepVerify, "Find the installed CLI"),
    ];

    /// <summary>
    /// Install the CLI, reporting into <paramref name="progress"/>. Never throws for an ordinary failure
    /// — a failed install is an <see cref="InstallOutcome"/> with <see cref="InstallOutcome.Succeeded"/>
    /// false and a message to show.
    /// </summary>
    public InstallOutcome Install(
        IProgress<OperationStepProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var method = InstallMethod.Winget;
        var failures = new List<string>();

        if (TryWinget(progress, cancellationToken, out var wingetError))
        {
            Skip(progress, StepDownload);
            Skip(progress, StepScript);
        }
        else
        {
            failures.Add(wingetError);
            method = InstallMethod.OfficialScript;
            if (!TryOfficialScript(progress, cancellationToken, out var scriptError))
            {
                failures.Add(scriptError);
                Report(progress, StepVerify, OperationStepState.Pending);
                return new InstallOutcome(method, AndroidCliLocation.Missing,
                    "Couldn't install the Android CLI. " + string.Join(" ", failures));
            }
        }

        // Verify by discovery rather than by trusting the installer's exit code — the only proof that
        // matters is that Emuwren can now find and run the thing.
        Report(progress, StepVerify, OperationStepState.Running);
        var location = locator.Locate(searchContext());
        if (!location.Found)
        {
            Report(progress, StepVerify, OperationStepState.Error, "not found after installing");
            return new InstallOutcome(method, location,
                "The installer reported success, but Emuwren still can't find android.exe. " +
                "Restarting Emuwren usually resolves it.");
        }

        Report(progress, StepVerify, OperationStepState.Done, location.ExecutablePath);
        return new InstallOutcome(method, location,
            $"Installed via {(method == InstallMethod.Winget ? "winget" : "Google's installer")}.");
    }

    /// <summary>Is winget available? Home uses this to say which route an install would take.</summary>
    public bool WingetAvailable() => FindWinget() is not null;

    bool TryWinget(IProgress<OperationStepProgress>? progress, CancellationToken token, out string error)
    {
        Report(progress, StepWinget, OperationStepState.Running);

        if (FindWinget() is not { } winget)
        {
            error = "winget isn't available on this machine.";
            Report(progress, StepWinget, OperationStepState.Warning, "not available");
            return false;
        }

        try
        {
            // --disable-interactivity matters: winget will otherwise stop for an agreement prompt that
            // nobody can answer, since this runs with no console attached.
            var result = runner.Run(winget,
                [
                    "install", "--id", AndroidCliLocator.WingetPackageId, "--exact",
                    "--accept-source-agreements", "--accept-package-agreements",
                    "--disable-interactivity",
                ],
                workingDirectory: null, token,
                line => Stream(progress, StepWinget, line));

            // winget, unlike the Android CLI, honours its exit codes.
            if (result.Success)
            {
                Report(progress, StepWinget, OperationStepState.Done);
                error = "";
                return true;
            }

            error = $"winget exited {result.ExitCode}.";
            Report(progress, StepWinget, OperationStepState.Warning, $"exit {result.ExitCode}");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = $"winget couldn't be run ({ex.Message}).";
            Report(progress, StepWinget, OperationStepState.Warning, "couldn't run");
            return false;
        }
    }

    bool TryOfficialScript(IProgress<OperationStepProgress>? progress, CancellationToken token, out string error)
    {
        var script = Path.Combine(Path.GetTempPath(), $"emuwren-android-install-{Guid.NewGuid():N}.cmd");

        Report(progress, StepDownload, OperationStepState.Running);
        try
        {
            // curl ships with Windows 10 1803+, and is what Google's own documented one-liner uses.
            var download = runner.Run("curl.exe", ["-fsSL", InstallScriptUrl, "-o", script],
                workingDirectory: null, token, line => Stream(progress, StepDownload, line));

            if (!download.Success || !probe.FileExists(script))
            {
                error = $"Couldn't download the installer from {InstallScriptUrl}.";
                Report(progress, StepDownload, OperationStepState.Error, "download failed");
                Report(progress, StepScript, OperationStepState.Pending);
                return false;
            }
            Report(progress, StepDownload, OperationStepState.Done);

            Report(progress, StepScript, OperationStepState.Running);
            var run = runner.Run(ComSpec(), ["/c", script],
                workingDirectory: null, token, line => Stream(progress, StepScript, line));

            if (!run.Success)
            {
                error = $"Google's installer exited {run.ExitCode}.";
                Report(progress, StepScript, OperationStepState.Error, $"exit {run.ExitCode}");
                return false;
            }

            Report(progress, StepScript, OperationStepState.Done);
            error = "";
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = $"Google's installer couldn't be run ({ex.Message}).";
            Report(progress, StepScript, OperationStepState.Error, "couldn't run");
            return false;
        }
        finally
        {
            try { if (File.Exists(script)) File.Delete(script); } catch { /* a stray temp .cmd is harmless */ }
        }
    }

    /// <summary>
    /// winget's executable. Resolved by searching the same directories as the CLI, rather than shelling
    /// out to a shell, so a missing winget is a clean "not available" instead of a process-start exception.
    /// </summary>
    string? FindWinget()
    {
        foreach (var dir in searchContext().PathDirectories)
        {
            var candidate = Path.Combine(dir, "winget.exe");
            if (probe.FileExists(candidate)) return candidate;
        }
        return null;
    }

    static string ComSpec() => Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";

    static void Report(IProgress<OperationStepProgress>? p, string id, OperationStepState state, string? detail = null)
        => p?.Report(new OperationStepProgress(id, state) { Detail = detail });

    static void Stream(IProgress<OperationStepProgress>? p, string id, string line)
        => p?.Report(new OperationStepProgress(id, OperationStepState.Running) { Output = line });

    /// <summary>Mark a step that didn't need to run, so the checklist doesn't leave it looking stalled.</summary>
    static void Skip(IProgress<OperationStepProgress>? p, string id)
        => Report(p, id, OperationStepState.Done, "not needed");
}
