using Emuwren.Core.Doctor;

namespace Emuwren.Core.Setup;

/// <summary>
/// Arranges a <see cref="DoctorReport"/> — the flat list of checks — into the six ordered steps of the
/// guided setup flow on Home. Pure, so the ordering and statuses can be tested against a hand-built report
/// without standing up the service graph, the same way <see cref="JavaChecks"/> is tested.
/// </summary>
/// <remarks>
/// The individual checks are still the source of truth: this doesn't re-decide whether the CLI is installed
/// or <c>ANDROID_HOME</c> is set, it groups the checks that already answered those questions and reuses their
/// wording. The two steps the dashboard never had — install <c>platform-tools</c> + <c>emulator</c>, and pick
/// a starter system image — are decided from disk state passed in (which packages are on disk, how many
/// system images are installed), because they're not environment questions.
/// </remarks>
public static class SetupPlanBuilder
{
    public const string JavaStepId = "step.java";
    public const string CliStepId = "step.cli";
    public const string PlatformToolsStepId = "step.platformTools";
    public const string SystemImageStepId = "step.systemImage";
    public const string AndroidHomeStepId = "step.androidHome";
    public const string PlatformToolsPathStepId = "step.platformToolsPath";

    /// <param name="report">The checks, already run.</param>
    /// <param name="platformToolsInstalled"><c>platform-tools</c> (adb) is on disk under the SDK root.</param>
    /// <param name="emulatorInstalled">The <c>emulator</c> package is on disk under the SDK root.</param>
    /// <param name="installedImageCount">How many system images are installed — the system-image step hides
    /// itself once there's at least one.</param>
    public static SetupPlan Build(
        DoctorReport report,
        bool platformToolsInstalled,
        bool emulatorInstalled,
        int installedImageCount)
    {
        var cliInstalled = Check(report, DoctorService.CliInstalledId)?.State == CheckState.Ok;

        var steps = new List<SetupStep>
        {
            Java(report),
            Cli(report),
            PlatformTools(report, cliInstalled, platformToolsInstalled, emulatorInstalled),
            SystemImage(cliInstalled, installedImageCount),
            AndroidHome(report),
            PlatformToolsPath(report),
        };

        return new SetupPlan(steps, report, platformToolsInstalled && emulatorInstalled);
    }

    // --- 1. Java (informational — Emuwren doesn't install a JDK) ---

    static SetupStep Java(DoctorReport report)
    {
        var details = report.Checks.Where(c => c.Id.StartsWith("java.", StringComparison.Ordinal)).ToArray();
        var allOk = details.All(c => c.State == CheckState.Ok);

        return new SetupStep(JavaStepId, "Java",
            allOk ? SetupStepStatus.Done : SetupStepStatus.Warning,
            allOk
                ? "A suitable JDK is installed and JAVA_HOME points at it."
                : "Android's command-line tools and the emulator need a JDK — Emuwren can't install one, but "
                  + "here's what it found so you can sort it.",
            SetupAction.None, details);
    }

    // --- 2. Install the Android CLI ---

    static SetupStep Cli(DoctorReport report)
    {
        var installed = Check(report, DoctorService.CliInstalledId)!;
        var details = report.Checks
            .Where(c => c.Id is DoctorService.CliOnPathId or DoctorService.CliVersionId)
            .ToArray();

        return installed.State == CheckState.Ok
            ? new SetupStep(CliStepId, "Install the Android CLI", SetupStepStatus.Done,
                installed.Detail, SetupAction.UpdateCli, details, installed.Path)
            : new SetupStep(CliStepId, "Install the Android CLI", SetupStepStatus.Todo,
                installed.Detail, SetupAction.InstallCli, details, installed.Path);
    }

    // --- 3. Install platform-tools + emulator (gates the SDK nav tab) ---

    static SetupStep PlatformTools(
        DoctorReport report, bool cliInstalled, bool platformTools, bool emulator)
    {
        // adb's reachability is folded under ANDROID_HOME, not here: adb can't be located until ANDROID_HOME
        // is set, so "can't tell — ANDROID_HOME isn't set" reads as a contradiction next to "installed".

        if (!cliInstalled)
            return new SetupStep(PlatformToolsStepId, "Install platform-tools + emulator",
                SetupStepStatus.Blocked,
                "Install the Android CLI first — it's what fetches these packages.",
                SetupAction.None);

        if (platformTools && emulator)
            return new SetupStep(PlatformToolsStepId, "Install platform-tools + emulator",
                SetupStepStatus.Done,
                "platform-tools (adb) and the emulator are installed. The SDK manager is unlocked in the nav.",
                SetupAction.None);

        var missing =
            !platformTools && !emulator ? "platform-tools (adb) and the emulator aren't installed yet"
            : !platformTools ? "platform-tools (adb) isn't installed yet"
            : "the emulator isn't installed yet";

        return new SetupStep(PlatformToolsStepId, "Install platform-tools + emulator",
            SetupStepStatus.Todo,
            $"{Capitalise(missing)}. Emuwren can install them — no admin needed. This also unlocks the SDK "
            + "manager in the nav.",
            SetupAction.InstallPlatformTools);
    }

    // --- 4. Recommend a starter system image (hidden once one is installed) ---

    static SetupStep SystemImage(bool cliInstalled, int installedImageCount)
    {
        if (installedImageCount > 0)
            return new SetupStep(SystemImageStepId, "Add a system image", SetupStepStatus.Hidden,
                $"{installedImageCount} system image{(installedImageCount == 1 ? "" : "s")} installed.");

        if (!cliInstalled)
            return new SetupStep(SystemImageStepId, "Add a system image", SetupStepStatus.Blocked,
                "Install the Android CLI first — Emuwren reads the catalogue through it.");

        return new SetupStep(SystemImageStepId, "Add a system image", SetupStepStatus.Todo,
            "You'll need a system image to run an emulator. Pick an API level and Emuwren installs a "
            + "Google APIs x86_64 image, its platform and the newest build-tools to get you started.",
            SetupAction.RecommendSystemImage);
    }

    // --- 5. Set ANDROID_HOME ---

    static SetupStep AndroidHome(DoctorReport report)
    {
        var check = Check(report, DoctorService.AndroidHomeId)!;
        // adb lives here: nothing can find it until ANDROID_HOME points at the SDK. The legacy-root warning
        // is the other ANDROID_HOME-adjacent check. Report order keeps adb above the legacy note.
        var details = report.Checks
            .Where(c => c.Id is DoctorService.AdbId or DoctorService.LegacyRootId)
            .ToArray();

        return new SetupStep(AndroidHomeStepId, "Set ANDROID_HOME",
            StatusFor(check.State), check.Detail, SetupAction.SetAndroidHome, details, check.Path);
    }

    // --- 6. Add platform-tools to the user PATH ---

    static SetupStep PlatformToolsPath(DoctorReport report)
    {
        var check = Check(report, DoctorService.PlatformToolsId)!;

        // The check offers "add to PATH" whether the entry is missing (a Problem, so Add) or present at
        // user scope (Ok, so the offer is really Remove). A machine-wide entry or an unreadable PATH carries
        // no fix, so there's nothing to offer.
        var action = check.Fix switch
        {
            CheckFix.AddPlatformToolsToPath when check.State == CheckState.Ok
                => SetupAction.RemovePlatformToolsFromPath,
            CheckFix.AddPlatformToolsToPath => SetupAction.AddPlatformToolsToPath,
            _ => SetupAction.None,
        };

        return new SetupStep(PlatformToolsPathStepId, "Add platform-tools to your PATH",
            StatusFor(check.State), check.Detail, action, Path: check.Path);
    }

    // --- helpers ---

    static DoctorCheck? Check(DoctorReport report, string id)
        => report.Checks.FirstOrDefault(c => c.Id == id);

    static SetupStepStatus StatusFor(CheckState state) => state switch
    {
        CheckState.Ok => SetupStepStatus.Done,
        CheckState.Warning => SetupStepStatus.Warning,
        _ => SetupStepStatus.Todo,
    };

    static string Capitalise(string text)
        => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
