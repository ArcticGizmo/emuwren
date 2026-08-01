using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Emuwren.Core.Doctor;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>One status row on Home: an indicator, a title, a sentence, and the fix button (if any).</summary>
public sealed partial class DoctorCheckViewModel(DoctorCheck check) : ViewModelBase
{
    public DoctorCheck Check { get; } = check;

    public string Id => Check.Id;
    public string Title => Check.Title;
    public string Detail => Check.Detail;
    public CheckFix Fix => Check.Fix;

    /// <summary>The path this check is about, shown monospaced on its own line under the sentence.</summary>
    public string? Path => Check.Path;

    public bool HasPath => Check.HasPath;

    /// <summary>Extra lines (the installed JDKs), each shown monospaced on its own line under the sentence.</summary>
    public IReadOnlyList<string> Bullets => Check.Bullets ?? [];

    public bool HasBullets => Check.HasBullets;

    /// <summary>True while this row's fix is running — disables the button and shows the busy label.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixLabel), nameof(CanFix))]
    private bool _isBusy;

    /// <summary>Green tick / amber bang / red cross, matching <see cref="CheckState"/>.</summary>
    public string Glyph => Check.State switch
    {
        CheckState.Ok => "✓",
        CheckState.Warning => "!",
        _ => "✕",
    };

    public IBrush StateBrush => Check.State switch
    {
        CheckState.Ok => Brush("OkBrush"),
        CheckState.Warning => Brush("WarnBrush"),
        _ => Brush("DangerBrush"),
    };

    public bool HasFix => Check.HasFix;

    public bool CanFix => HasFix && !IsBusy;

    /// <summary>
    /// The button's text. A satisfied check still offers its action — but as "Change" rather than "Set",
    /// because pointing ANDROID_HOME somewhere else is a legitimate thing to want.
    /// </summary>
    public string FixLabel => IsBusy
        ? "Working…"
        : Fix switch
        {
            CheckFix.InstallCli => "Install the Android CLI",
            CheckFix.UpdateCli => "Check for a CLI update",
            CheckFix.SetAndroidHome => Check.State == CheckState.Ok ? "Change…" : "Set ANDROID_HOME…",
            CheckFix.AddPlatformToolsToPath =>
                Check.State == CheckState.Ok ? "Remove from PATH" : "Add to PATH",
            _ => "",
        };

    /// <summary>
    /// True when this row's action <b>undoes</b> something rather than fixing it, so the view can style it
    /// as destructive instead of as a call to action.
    /// </summary>
    public bool FixIsUndo => Fix == CheckFix.AddPlatformToolsToPath && Check.State == CheckState.Ok;
}
