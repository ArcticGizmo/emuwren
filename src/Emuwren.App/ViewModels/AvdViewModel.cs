using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Emuwren.Core.Emulator;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>One AVD in the list: its name, what it is, and whether it's running.</summary>
public sealed partial class AvdViewModel(AvdStatus status) : ViewModelBase
{
    public AvdStatus Status { get; } = status;

    public AvdInfo Avd => Status.Avd;

    public string Name => Avd.Name;
    public string DisplayName => Avd.DisplayName;

    /// <summary>"API 36 · x86_64 · google_apis_playstore".</summary>
    public string Summary => Avd.Summary;

    public string StateLabel => Status.StateLabel;
    public bool IsRunning => Status.IsRunning;
    public bool IsReady => Status.IsReady;

    /// <summary>The adb serial while it's up, for the Debug tab.</summary>
    public string? Serial => Status.Running?.Serial;

    /// <summary>Green when booted, amber while starting, muted when stopped.</summary>
    public IBrush StateBrush => Status switch
    {
        { IsReady: true } => Brush("OkBrush"),
        { IsRunning: true } => Brush("WarnBrush"),
        _ => Brush("MutedBrush"),
    };

    /// <summary>A Play-enabled image has no root, which changes what debugging is possible.</summary>
    public bool PlayStore => Avd.PlayStore;
}
