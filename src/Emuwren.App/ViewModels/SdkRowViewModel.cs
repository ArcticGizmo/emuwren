using System;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Emuwren.Core.Sdk;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>
/// A row in the SDK list. The list is flat — group headers and packages interleaved — rather than nested,
/// so it can be virtualised: a stock catalogue is ~600 packages, and nested <c>ItemsControl</c>s don't
/// virtualise.
/// </summary>
public abstract class SdkListItem : ViewModelBase;

/// <summary>A group header: the category and API level, with a count.</summary>
public sealed class SdkGroupRowViewModel(SdkGroup group) : SdkListItem
{
    public string Title { get; } = group.Title;
    public string Summary { get; } = group.Summary;
}

/// <summary>One package, with the checkbox state the multi-select actions read.</summary>
public sealed partial class SdkPackageRowViewModel(SdkPackage package) : SdkListItem
{
    public SdkPackage Package { get; } = package;

    public string Path => Package.Path;
    public string Description => Package.Description;
    public string VersionDisplay => Package.VersionDisplay;
    public bool Installed => Package.Installed;
    public bool HasUpdate => Package.HasUpdate;

    /// <summary>Ticked for the install/remove actions. Owned by the page, which persists it across filters.</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>
    /// The most specific part of the path, shown as the row's title — the ABI for a system image, the
    /// version for build-tools. The group header already carries the category and API level, so repeating
    /// the whole path on every row would be noise.
    /// </summary>
    public string Leaf => Package.LeafName;

    /// <summary>
    /// Show the full package id under the row when it says more than <see cref="Leaf"/> does. It's the
    /// exact string the CLI takes back, so someone who knows what they want can search for it and read off
    /// what they found — a leaf of "x86_64" under two levels of heading doesn't identify a package.
    /// </summary>
    /// <remarks>Suppressed for the bare packages, where the path and the leaf are the same word and showing
    /// both would just print <c>emulator</c> twice.</remarks>
    public bool ShowPath => !string.Equals(Path, Leaf, StringComparison.Ordinal);

    /// <summary>The system-image flavour, shown between the leaf and the description when there is one.</summary>
    public string? Variant => Package.Variant;

    public bool HasVariant => Variant is { Length: > 0 };

    /// <summary>
    /// Badge the two packages every setup needs, so they read as a recommendation rather than as two more
    /// rows among six hundred. They're sorted to the top of the list as well — the tag is what says why.
    /// </summary>
    public bool IsEssential => Package.IsEssential;

    /// <summary>A short status word: what state this package is in.</summary>
    public string Status => HasUpdate ? "update" : Installed ? "installed" : "";

    public bool HasStatus => Status.Length > 0;

    public IBrush StatusBrush => HasUpdate ? Brush("WarnBrush") : Brush("OkBrush");

    /// <summary>Installed rows read at full strength; not-yet-installed ones are dimmed.</summary>
    public IBrush LeafBrush => Installed ? Brush("TitleBrush") : Brush("FgBrush");
}
