using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Settings;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The Settings page (pinned to the bottom nav): the SDK release channel, an SDK path override, the
/// logcat buffer size, and the changelog toggle.
/// </summary>
public partial class SettingsViewModel : PageViewModel
{
    readonly AppServices _services;

    public override string Title => "Settings";

    /// <summary>Suppresses the persist-on-change handlers while fields are being loaded from the store.</summary>
    bool _loading;

    /// <summary>Opens a folder picker, supplied by the view.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    [ObservableProperty] private bool _showChangelogOnUpdate;

    [ObservableProperty] private SdkChannel _channel;

    public IReadOnlyList<SdkChannel> Channels => [SdkChannel.Stable, SdkChannel.Beta, SdkChannel.Canary];

    /// <summary>Explains what the selected channel actually changes, since it's not obvious.</summary>
    public string ChannelHelp => Channel switch
    {
        SdkChannel.Beta => "The SDK page lists and installs beta packages as well as stable ones.",
        SdkChannel.Canary => "The SDK page includes canary packages — the newest, and the least tested.",
        _ => "Only stable packages are listed and installed.",
    };

    // Held as text so a half-typed number doesn't fight the user, and validated on save.
    [ObservableProperty] private string _sdkPathOverride = "";
    [ObservableProperty] private string _logcatBufferText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private bool _messageIsError;

    public bool HasMessage => Message.Length > 0;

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
        Channel = s.Channel;
        SdkPathOverride = s.SdkPathOverride ?? "";
        LogcatBufferText = s.LogcatBufferLines.ToString(CultureInfo.InvariantCulture);
        _loading = false;
    }

    // The toggles persist immediately — there's nothing to validate about them.
    partial void OnShowChangelogOnUpdateChanged(bool value) => PersistToggle(s => s.ShowChangelogOnUpdate = value);

    partial void OnChannelChanged(SdkChannel value)
    {
        OnPropertyChanged(nameof(ChannelHelp));
        // The SDK page caches its catalogue, so a channel change only shows up on its next refresh.
        PersistToggle(s => s.Channel = value);
        if (!_loading) Note("Channel saved. Refresh the SDK page to see its packages.");
    }

    void PersistToggle(Action<EmuwrenSettings> change)
    {
        if (_loading) return;
        var s = _services.Settings.Get();
        change(s);
        _services.Settings.Save(s);
    }

    /// <summary>Pick the SDK folder rather than typing the path.</summary>
    [RelayCommand]
    private async Task BrowseForSdkAsync()
    {
        if (PickFolder is null) return;
        if (await PickFolder() is { Length: > 0 } picked) SdkPathOverride = picked;
    }

    /// <summary>Save the two fields that can be wrong, reporting the first problem plainly.</summary>
    [RelayCommand]
    private void Save()
    {
        var settings = _services.Settings.Get();

        if (!int.TryParse(LogcatBufferText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lines))
        {
            Fail($"“{LogcatBufferText.Trim()}” isn't a number of lines.");
            return;
        }

        settings.LogcatBufferLines = lines;
        settings.SdkPathOverride = SdkPathOverride.Trim() is { Length: > 0 } path ? path : null;

        try
        {
            _services.Settings.Save(settings);
        }
        catch (ArgumentException ex)
        {
            Fail(ex.Message);
            return;
        }

        LoadFromStore();
        Note(settings.SdkPathOverride is null
            ? "Saved. The Android CLI will use ANDROID_HOME to find the SDK."
            : $"Saved. Emuwren will pass --sdk={settings.SdkPathOverride} to the CLI.");

        // The SDK path decides where adb and the emulator are found, which Home reports on.
        _services.NotifyStateChanged();
    }

    /// <summary>Clear the override and go back to letting <c>ANDROID_HOME</c> decide.</summary>
    [RelayCommand]
    private void ClearSdkOverride()
    {
        SdkPathOverride = "";
        Save();
    }

    void Note(string message)
    {
        Message = message;
        MessageIsError = false;
    }

    void Fail(string message)
    {
        Message = message;
        MessageIsError = true;
    }
}
