using Emuwren.Core.Doctor;

namespace Emuwren.Core.Setup;

/// <summary>Where a setup step stands.</summary>
public enum SetupStepStatus
{
    /// <summary>Satisfied — nothing to do.</summary>
    Done,

    /// <summary>Not done, and the user can act on it now. The first of these is the "do this next" step.</summary>
    Todo,

    /// <summary>Works, but something is off and worth reading. Informational — not a blocker.</summary>
    Warning,

    /// <summary>Not done, and a step above it has to be finished first (e.g. install the CLI before packages).</summary>
    Blocked,

    /// <summary>Not shown at all — the step is moot (e.g. "pick a system image" once one is installed).</summary>
    Hidden,
}

/// <summary>The action a step's button runs. The UI maps each to a command on the Home page.</summary>
public enum SetupAction
{
    None,
    InstallCli,
    UpdateCli,
    InstallPlatformTools,
    RecommendSystemImage,
    SetAndroidHome,
    AddPlatformToolsToPath,
    RemovePlatformToolsFromPath,
}

/// <summary>
/// One step in the guided setup flow on Home: a title, where it stands, a sentence, the action it offers,
/// and the underlying <see cref="DoctorCheck"/>s folded beneath it as detail (the per-JDK list, a version
/// mismatch warning, and so on — kept so nothing the flat dashboard used to show is lost).
/// </summary>
/// <param name="Id">Stable key, so the UI and tests can find a specific step.</param>
/// <param name="Title">Short label, e.g. "Install platform-tools".</param>
/// <param name="Status">Done / Todo / Warning / Blocked / Hidden.</param>
/// <param name="Summary">One sentence the user reads.</param>
/// <param name="Action">What the step's button does, if anything.</param>
/// <param name="Details">The checks this step owns, shown as secondary lines under the summary.</param>
/// <param name="Path">A filesystem path this step is about, if it has one, rendered on its own line.</param>
public sealed record SetupStep(
    string Id,
    string Title,
    SetupStepStatus Status,
    string Summary,
    SetupAction Action = SetupAction.None,
    IReadOnlyList<DoctorCheck>? Details = null,
    string? Path = null)
{
    public bool HasAction => Action != SetupAction.None;

    public bool HasPath => !string.IsNullOrWhiteSpace(Path);

    public IReadOnlyList<DoctorCheck> DetailChecks => Details ?? [];

    public bool HasDetails => DetailChecks.Count > 0;
}

/// <summary>Where an SDK root came from — the precedence <see cref="SetupService"/> resolves it by.</summary>
public enum SdkRootSource
{
    /// <summary>Nothing to probe: no override, no <c>ANDROID_HOME</c>, and the CLI didn't report a path.</summary>
    None,

    /// <summary>The SDK path override in Settings.</summary>
    Override,

    /// <summary>The effective <c>ANDROID_HOME</c>.</summary>
    AndroidHome,

    /// <summary>The path <c>android info</c> reports, used while <c>ANDROID_HOME</c> isn't set yet.</summary>
    CliReported,
}

/// <summary>
/// What the setup flow looked at on disk to decide the install steps — kept so the doctor report can show it.
/// "The installer said success but the step won't tick" is always this root disagreeing with where the CLI
/// put the packages, and nothing else on screen says which folder was probed.
/// </summary>
/// <param name="Root">The SDK root probed, or null when there was nothing to probe.</param>
/// <param name="Source">Where <paramref name="Root"/> came from.</param>
/// <param name="AdbFound"><c>platform-tools\adb.exe</c> exists under the root.</param>
/// <param name="EmulatorFound"><c>emulator\emulator.exe</c> exists under the root.</param>
/// <param name="SystemImageCount">System images found under the root.</param>
public sealed record SdkDetection(
    string? Root,
    SdkRootSource Source,
    bool AdbFound,
    bool EmulatorFound,
    int SystemImageCount);

/// <summary>The whole guided flow: the steps in order, plus the raw report the actions need.</summary>
/// <param name="Steps">Every step, in the order it should be shown (including <see cref="SetupStepStatus.Hidden"/> ones).</param>
/// <param name="Report">The doctor report the plan was built from — the fixes read their raw data from it.</param>
/// <param name="EssentialsInstalled"><c>platform-tools</c> and the <c>emulator</c> are both installed —
/// the signal the shell uses to reveal the SDK manager in the nav.</param>
public sealed record SetupPlan(IReadOnlyList<SetupStep> Steps, DoctorReport Report, bool EssentialsInstalled)
{
    /// <summary>What was probed on disk to decide the install steps. Null for a plan built by hand.</summary>
    public SdkDetection? Detection { get; init; }

    /// <summary>The steps actually shown — everything that isn't <see cref="SetupStepStatus.Hidden"/>.</summary>
    public IReadOnlyList<SetupStep> Visible =>
        Steps.Where(s => s.Status != SetupStepStatus.Hidden).ToArray();

    /// <summary>The id of the first "do this next" step (the first <see cref="SetupStepStatus.Todo"/>), or null.</summary>
    public string? CurrentStepId =>
        Steps.FirstOrDefault(s => s.Status == SetupStepStatus.Todo)?.Id;

    /// <summary>Everything is either done or an informational warning — nothing left to act on.</summary>
    public bool AllClear => Visible.All(s => s.Status is SetupStepStatus.Done or SetupStepStatus.Warning);

    /// <summary>How many visible steps still need action — drives the summary line and the nav count.</summary>
    public int OutstandingCount =>
        Visible.Count(s => s.Status is SetupStepStatus.Todo or SetupStepStatus.Blocked);
}
