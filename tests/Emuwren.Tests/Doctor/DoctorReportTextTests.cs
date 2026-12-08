using Emuwren.Core.Cli;
using Emuwren.Core.Doctor;
using Emuwren.Core.Env;
using Emuwren.Core.Setup;

namespace Emuwren.Tests.Doctor;

/// <summary>
/// The plain-text report shared by <c>emuwren doctor</c> and the in-app doctor window. Its SDK detection
/// section is there to diagnose one failure — an install that succeeds but never ticks on Home — so the
/// tests lean on that.
/// </summary>
public class DoctorReportTextTests
{
    static readonly EnvironmentReport Env =
        new(null, VariableScope.NotSet, false, false, null, VariableScope.NotSet, true, null);

    static SetupPlan Plan(SdkDetection? detection, string? cliSdk = @"C:\sdk", params DoctorCheck[] checks)
    {
        var info = new AndroidCliInfo(cliSdk, "1.0.100", "1.0.100");
        var report = new DoctorReport(checks, AndroidCliLocation.Missing, info, Env, cliSdk);
        return new SetupPlan([], report, false) { Detection = detection };
    }

    [Fact]
    public void Each_check_prints_its_mark_title_detail_path_and_bullets()
    {
        var text = DoctorReportText.Format(Plan(null, checks:
        [
            new DoctorCheck("a", "Android CLI", CheckState.Ok, "Installed at", Path: @"C:\cli\android.exe"),
            new DoctorCheck("b", "Installed JDKs", CheckState.Warning, "2 installed", Bullets: ["• one", "• two"]),
            new DoctorCheck("c", "ANDROID_HOME", CheckState.Problem, "Not set."),
        ]));

        Assert.Contains("[ ok ] Android CLI\n       Installed at\n       C:\\cli\\android.exe", Normalise(text));
        Assert.Contains("[warn] Installed JDKs\n       2 installed\n       • one\n       • two", Normalise(text));
        Assert.Contains("[FAIL] ANDROID_HOME\n       Not set.", Normalise(text));
        Assert.EndsWith("1 problem(s).", text);
    }

    [Fact]
    public void The_preamble_comes_first()
    {
        var text = DoctorReportText.Format(Plan(null), ["Emuwren v1.2.3", "Architecture: Arm64"]);

        Assert.StartsWith("Emuwren v1.2.3", text);
        Assert.Contains("Architecture: Arm64", text);
    }

    [Fact]
    public void Detection_shows_the_probed_folder_where_it_came_from_and_what_was_in_it()
    {
        var text = DoctorReportText.Format(Plan(
            new SdkDetection(@"C:\sdk", SdkRootSource.AndroidHome, AdbFound: true, EmulatorFound: false, 2)));

        Assert.Contains(@"Probed:          C:\sdk (from ANDROID_HOME)", text);
        Assert.Contains("adb.exe:         found", text);
        Assert.Contains("emulator.exe:    missing", text);
        Assert.Contains("System images:   2", text);
        Assert.Contains(@"CLI reports SDK: C:\sdk", text);
        Assert.Contains("CLI version:     1.0.100", text);
    }

    [Fact]
    public void A_cli_sdk_that_differs_from_the_probed_folder_is_called_out()
    {
        // The exact shape of "the installer said success but the step won't tick".
        var text = DoctorReportText.Format(Plan(
            new SdkDetection(@"D:\Android\Sdk", SdkRootSource.AndroidHome, false, false, 0), cliSdk: @"C:\sdk"));

        Assert.Contains("disagree about the SDK folder", text);
    }

    [Fact]
    public void The_same_folder_spelt_differently_is_not_a_disagreement()
    {
        var text = DoctorReportText.Format(Plan(
            new SdkDetection(@"c:\SDK\", SdkRootSource.AndroidHome, true, true, 0), cliSdk: @"C:\sdk"));

        Assert.DoesNotContain("disagree", text);
    }

    [Fact]
    public void Nothing_to_probe_says_why()
    {
        var text = DoctorReportText.Format(Plan(
            new SdkDetection(null, SdkRootSource.None, false, false, 0), cliSdk: null));

        Assert.Contains("nothing — no override, no ANDROID_HOME, and the CLI reported no SDK", text);
        Assert.Contains("CLI reports SDK: unknown", text);
        Assert.DoesNotContain("adb.exe:", text);
    }

    [Fact]
    public void A_clean_report_says_so()
        => Assert.EndsWith("Everything's set up.", DoctorReportText.Format(Plan(null)));

    static string Normalise(string text) => text.Replace("\r\n", "\n");
}
