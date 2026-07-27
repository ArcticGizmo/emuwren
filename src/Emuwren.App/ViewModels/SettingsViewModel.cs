using CommunityToolkit.Mvvm.ComponentModel;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The Settings page (pinned to the bottom nav): the changelog toggle now, plus the SDK channel, SDK
/// path override, and logcat buffer size once the pages that use them exist (M3/M4).
/// </summary>
public partial class SettingsViewModel : PageViewModel
{
    readonly AppServices _services;

    public override string Title => "Settings";

    /// <summary>Suppresses the persist-on-change handlers while fields are being loaded from the store.</summary>
    bool _loading;

    [ObservableProperty] private bool _showChangelogOnUpdate;

    public SettingsViewModel(AppServices services)
    {
        _services = services;
        LoadFromStore();
    }

    protected override void OnActivated() => LoadFromStore();

    void LoadFromStore()
    {
        var s = _services.Settings.Get();
        _loading = true;
        ShowChangelogOnUpdate = s.ShowChangelogOnUpdate;
        _loading = false;
    }

    // The changelog toggle persists immediately — there's no Save button on this page yet.
    partial void OnShowChangelogOnUpdateChanged(bool value)
    {
        if (_loading) return;
        var s = _services.Settings.Get();
        s.ShowChangelogOnUpdate = value;
        _services.Settings.Save(s);
    }
}
