using Emuwren.Core.Cli;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;

namespace Emuwren.Tests.Cli;

public class AndroidCliInstallerTests
{
    const string WingetDir = @"C:\winget";
    const string Winget = @"C:\winget\winget.exe";
    const string InstalledExe = @"C:\winget\android.exe";

    static CliSearchContext Context(params string[] dirs)
        => new(null, dirs, @"C:\nope\local", @"C:\nope\profile");

    /// <param name="hasWinget">Whether winget.exe is on the search path.</param>
    /// <param name="appearsAfterInstall">Whether android.exe shows up once the install has "run" —
    /// modelled by adding it to the probe up front, since verification happens afterwards.</param>
    static (AndroidCliInstaller Installer, RecordingProcessRunner Process, FakeFileProbe Probe) Build(
        bool hasWinget = true, bool appearsAfterInstall = true, int wingetExit = 0)
    {
        var probe = new FakeFileProbe();
        if (hasWinget) probe.WithFile(Winget);
        if (appearsAfterInstall) probe.WithFile(InstalledExe);

        var process = new RecordingProcessRunner();
        process.Responds((exe, _) => exe == Winget
            ? new ProcessResult("", [], wingetExit, "Successfully installed", "")
            : null);

        var locator = new AndroidCliLocator(probe);
        return (new AndroidCliInstaller(process, probe, locator, () => Context(WingetDir)), process, probe);
    }

    [Fact]
    public void Prefers_winget_and_passes_the_non_interactive_flags()
    {
        var (installer, process, _) = Build();

        var outcome = installer.Install();

        Assert.True(outcome.Succeeded);
        Assert.Equal(InstallMethod.Winget, outcome.Method);

        var call = Assert.Single(process.Calls);
        Assert.Equal(Winget, call.Executable);
        Assert.Contains("install", call.Arguments);
        Assert.Contains("--id", call.Arguments);
        Assert.Contains("Google.AndroidCLI", call.Arguments);
        // --exact stops a fuzzy match installing something else entirely.
        Assert.Contains("--exact", call.Arguments);
        // Without these, winget stops for prompts nobody can answer — there's no console attached.
        Assert.Contains("--accept-source-agreements", call.Arguments);
        Assert.Contains("--accept-package-agreements", call.Arguments);
        Assert.Contains("--disable-interactivity", call.Arguments);
    }

    [Fact]
    public void Never_downloads_the_script_when_winget_worked()
    {
        var (installer, process, _) = Build();

        installer.Install();

        Assert.DoesNotContain(process.Calls, c => c.Executable.Contains("curl", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Falls_back_to_googles_installer_when_winget_is_absent()
    {
        var (installer, process, _) = Build(hasWinget: false);

        var outcome = installer.Install();

        Assert.Equal(InstallMethod.OfficialScript, outcome.Method);
        Assert.Contains(process.Calls, c => c.Executable.EndsWith("curl.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(process.Calls, c => c.Arguments.Contains(AndroidCliInstaller.InstallScriptUrl));
    }

    [Fact]
    public void Falls_back_when_winget_runs_but_fails()
    {
        var (installer, process, _) = Build(wingetExit: 1);

        var outcome = installer.Install();

        // winget honours its exit codes (unlike the Android CLI), so a non-zero exit is a real failure.
        Assert.Equal(InstallMethod.OfficialScript, outcome.Method);
        Assert.Contains(process.Calls, c => c.Executable == Winget);
        Assert.Contains(process.Calls, c => c.Executable.EndsWith("curl.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Uses_the_per_user_script_not_the_admin_one()
    {
        // install_admin.cmd would need elevation, which Emuwren never asks for.
        Assert.EndsWith("/install.cmd", AndroidCliInstaller.InstallScriptUrl);
        Assert.DoesNotContain("admin", AndroidCliInstaller.InstallScriptUrl);
    }

    [Fact]
    public void Reports_failure_when_the_cli_still_isnt_there_afterwards()
    {
        // Success is "Emuwren can now find it", not "the installer said OK" — the only proof that matters.
        var (installer, _, _) = Build(appearsAfterInstall: false);

        var outcome = installer.Install();

        Assert.False(outcome.Succeeded);
        Assert.Contains("can't find android.exe", outcome.Message);
    }

    [Fact]
    public void Reports_failure_when_both_routes_are_unavailable()
    {
        var probe = new FakeFileProbe();               // no winget, and curl will fail
        var process = new RecordingProcessRunner();
        process.Responds((_, _) => new ProcessResult("", [], 1, "", "nope"));

        var installer = new AndroidCliInstaller(process, probe, new AndroidCliLocator(probe),
            () => Context(WingetDir));

        var outcome = installer.Install();

        Assert.False(outcome.Succeeded);
        Assert.Contains("Couldn't install", outcome.Message);
        // Both reasons are surfaced, so the user isn't told only about the fallback.
        Assert.Contains("winget", outcome.Message);
    }

    [Fact]
    public void Every_planned_step_gets_reported_so_no_row_is_left_spinning()
    {
        var (installer, _, _) = Build();
        var reported = new List<OperationStepProgress>();

        installer.Install(new Progress<OperationStepProgress>(reported.Add));

        // Progress<T> posts asynchronously in general, but with no sync context it runs inline here.
        var settled = reported
            .Where(r => r.Output is null && r.State != OperationStepState.Running)
            .Select(r => r.StepId)
            .ToHashSet();

        foreach (var step in AndroidCliInstaller.Plan())
            Assert.Contains(step.Id, settled);
    }

    [Fact]
    public void The_skipped_fallback_steps_are_marked_not_needed_rather_than_left_pending()
    {
        var (installer, _, _) = Build();
        var reported = new List<OperationStepProgress>();

        installer.Install(new Progress<OperationStepProgress>(reported.Add));

        var download = reported.Last(r => r.StepId == AndroidCliInstaller.StepDownload && r.Output is null);
        Assert.Equal(OperationStepState.Done, download.State);
        Assert.Equal("not needed", download.Detail);
    }

    [Fact]
    public void WingetAvailable_reflects_whether_it_is_on_the_search_path()
    {
        Assert.True(Build().Installer.WingetAvailable());
        Assert.False(Build(hasWinget: false).Installer.WingetAvailable());
    }

    [Fact]
    public void The_plan_lists_every_step_the_installer_reports_against()
    {
        var ids = AndroidCliInstaller.Plan().Select(s => s.Id).ToArray();

        Assert.Equal(
        [
            AndroidCliInstaller.StepWinget,
            AndroidCliInstaller.StepDownload,
            AndroidCliInstaller.StepScript,
            AndroidCliInstaller.StepVerify,
        ], ids);
    }
}
