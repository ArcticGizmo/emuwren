using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Emuwren.Core.Setup;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>
/// One step in the guided setup flow on Home: a numbered marker, a title, a sentence, the action it offers,
/// and the doctor checks it owns folded beneath as detail (reusing <see cref="DoctorCheckViewModel"/> so the
/// warnings render exactly as the old flat dashboard did).
/// </summary>
public sealed partial class SetupStepViewModel : ViewModelBase
{
    public SetupStep Step { get; }

    /// <summary>1-based position among the <b>visible</b> steps — assigned by the Home page.</summary>
    public int Number { get; }

    /// <summary>True for the single "do this next" step, so the view can lift it.</summary>
    public bool IsCurrent { get; }

    public SetupStepViewModel(SetupStep step, int number, bool isCurrent)
    {
        Step = step;
        Number = number;
        IsCurrent = isCurrent;
        Details = step.DetailChecks.Select(c => new DoctorCheckViewModel(c)).ToArray();
    }

    public string Id => Step.Id;
    public string Title => Step.Title;
    public string Summary => Step.Summary;
    public string? Path => Step.Path;
    public bool HasPath => Step.HasPath;

    public IReadOnlyList<DoctorCheckViewModel> Details { get; }
    public bool HasDetails => Details.Count > 0;

    /// <summary>True while this step's action is running — disables the button and shows the busy label.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel), nameof(CanAct))]
    private bool _isBusy;

    public bool IsBlocked => Step.Status == SetupStepStatus.Blocked;

    /// <summary>A tick once done; a bang for a warning; otherwise the step number.</summary>
    public string Marker => Step.Status switch
    {
        SetupStepStatus.Done => "✓",
        SetupStepStatus.Warning => "!",
        _ => Number.ToString(),
    };

    /// <summary>The colour of the numbered marker, matching the status.</summary>
    public IBrush MarkerBrush => Step.Status switch
    {
        SetupStepStatus.Done => Brush("OkBrush"),
        SetupStepStatus.Warning => Brush("WarnBrush"),
        SetupStepStatus.Blocked => Brush("MutedBrush"),
        _ => IsCurrent ? Brush("AccentBrush") : Brush("FgBrush"),
    };

    /// <summary>A short status word for the pill next to the title.</summary>
    public string StatusLabel => Step.Status switch
    {
        SetupStepStatus.Done => "Done",
        SetupStepStatus.Warning => "Heads-up",
        SetupStepStatus.Blocked => "Blocked",
        _ => IsCurrent ? "Do this next" : "To do",
    };

    public bool HasAction => Step.HasAction;

    public bool CanAct => HasAction && !IsBusy;

    /// <summary>
    /// True when the action <b>undoes</b> something (removing the PATH entry) rather than moving setup
    /// forward, so the view can style it as destructive rather than as a call to action.
    /// </summary>
    public bool ActionIsUndo => Step.Action == SetupAction.RemovePlatformToolsFromPath;

    public string ActionLabel => IsBusy
        ? "Working…"
        : Step.Action switch
        {
            SetupAction.InstallCli => "Install the Android CLI",
            SetupAction.UpdateCli => "Check for updates",
            SetupAction.InstallPlatformTools => "Install platform-tools + emulator",
            SetupAction.RecommendSystemImage => "Choose a system image…",
            SetupAction.SetAndroidHome => Step.Status == SetupStepStatus.Done ? "Change…" : "Set ANDROID_HOME…",
            SetupAction.AddPlatformToolsToPath => "Add to PATH",
            SetupAction.RemovePlatformToolsFromPath => "Remove from PATH",
            _ => "",
        };
}
