using System.Text;
using Emuwren.Core.Setup;

namespace Emuwren.Core.Doctor;

/// <summary>
/// The doctor report as plain text — what <c>emuwren doctor</c> prints and what the in-app doctor window
/// shows and copies. One formatter so the two can't drift: a report pasted into an issue reads the same
/// whichever way it was produced.
/// </summary>
public static class DoctorReportText
{
    /// <param name="plan">The setup plan, whose <see cref="SetupPlan.Report"/> holds the checks.</param>
    /// <param name="preamble">Lines printed first — the app version and OS, which Core can't know.</param>
    public static string Format(SetupPlan plan, IEnumerable<string>? preamble = null)
    {
        var report = plan.Report;
        var text = new StringBuilder();

        if (preamble is not null)
        {
            foreach (var line in preamble) text.AppendLine(line);
            text.AppendLine();
        }

        foreach (var check in report.Checks)
        {
            var mark = check.State switch
            {
                CheckState.Ok => "[ ok ]",
                CheckState.Warning => "[warn]",
                _ => "[FAIL]",
            };
            text.AppendLine($"{mark} {check.Title}");
            text.AppendLine($"       {check.Detail}");
            if (check.Path is { Length: > 0 } path)
                text.AppendLine($"       {path}");
            foreach (var bullet in check.Bullets ?? [])
                text.AppendLine($"       {bullet}");
        }

        if (plan.Detection is { } detection)
        {
            text.AppendLine();
            AppendDetection(text, detection, report);
        }

        text.AppendLine();
        text.Append(report.AllClear ? "Everything's set up." : $"{report.ProblemCount} problem(s).");
        return text.ToString();
    }

    /// <summary>
    /// The folder the install steps probed, what was in it, and what the CLI thinks its SDK is. The section
    /// exists for one failure: an install the CLI reports as successful that Home never ticks, which is
    /// always these two folders disagreeing.
    /// </summary>
    static void AppendDetection(StringBuilder text, SdkDetection detection, DoctorReport report)
    {
        text.AppendLine("SDK detection — the folder Home's install steps look in");

        var from = detection.Source switch
        {
            SdkRootSource.Override => " (from the SDK path override in Settings)",
            SdkRootSource.AndroidHome => " (from ANDROID_HOME)",
            SdkRootSource.CliReported => " (ANDROID_HOME isn't set, so the CLI's own SDK path)",
            _ => "",
        };
        text.AppendLine($"       Probed:          {detection.Root ?? "nothing — no override, no ANDROID_HOME, and the CLI reported no SDK"}{from}");

        if (detection.Root is not null)
        {
            text.AppendLine($"       adb.exe:         {Found(detection.AdbFound)}");
            text.AppendLine($"       emulator.exe:    {Found(detection.EmulatorFound)}");
            text.AppendLine($"       System images:   {detection.SystemImageCount}");
        }

        var cliSdk = report.Info.SdkPath;
        text.AppendLine($"       CLI reports SDK: {cliSdk ?? "unknown"}");

        var version = report.Info.Version is { Length: > 0 } v
            ? report.Info.VersionsDisagree ? $"{v} (launcher {report.Info.LauncherVersion})" : v
            : "unknown";
        text.AppendLine($"       CLI version:     {version}");

        if (detection.Root is { Length: > 0 } root && cliSdk is { Length: > 0 } && !SamePath(root, cliSdk))
        {
            text.AppendLine("       [warn] The CLI and Home disagree about the SDK folder, so packages the CLI");
            text.AppendLine("              installs won't show up as installed here.");
        }
    }

    static string Found(bool found) => found ? "found" : "missing";

    static bool SamePath(string a, string b)
        => string.Equals(a.Trim().TrimEnd('\\', '/'), b.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
