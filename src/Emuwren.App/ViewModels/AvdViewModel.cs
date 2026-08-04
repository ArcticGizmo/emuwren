using System.Collections.Generic;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Emuwren.Core.Emulator;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>One AVD in the list: its name, what it is, whether it's running, and which project(s) it's from.</summary>
public sealed partial class AvdViewModel(AvdStatus status, IReadOnlyList<string>? projects = null) : ViewModelBase
{
    public AvdStatus Status { get; } = status;

    public AvdInfo Avd => Status.Avd;

    /// <summary>The project(s) this device belongs to — derived from its name (see <c>ProjectTagIndex</c>).</summary>
    public IReadOnlyList<string> Projects { get; } = projects ?? [];

    /// <summary>True when the device belongs to at least one project — drives the list chip.</summary>
    public bool HasProject => Projects.Count > 0;

    /// <summary>The chip text: the project name, or "a, b" when a device is claimed by more than one.</summary>
    public string ProjectLabel => string.Join(", ", Projects);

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
