using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.App.Updates;
using Emuwren.Core.Store;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The app shell: owns the pages, the left-nav rows, the update banner, and which page is showing.
/// </summary>
public partial class MainWindowViewModel : ViewModelBase
{
    /// <summary>Navigation between pages, handed to any page that offers a jump elsewhere.</summary>
    readonly Navigator _nav;

    /// <summary>The navigable pages, in workflow order.</summary>
    public IReadOnlyList<PageViewModel> Pages { get; }

    /// <summary>Left-nav rows: page entries interleaved with section headers ("Manage" / "Run").</summary>
    public IReadOnlyList<object> NavItems { get; }

    /// <summary>The Settings page — pinned to the bottom of the nav, outside the workflow sequence.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>The About page — pinned to the bottom of the nav, outside the workflow sequence.</summary>
    public AboutViewModel About { get; }

    [ObservableProperty] private PageViewModel _currentPage;

    /// <summary>Non-null when a newer version is available; drives the top notification bar.</summary>
    [ObservableProperty] private string? _updateNotice;

    /// <summary>True when this is an isolated dev instance — drives the pink "- DEV" nav badge.</summary>
    public bool IsDevInstance => AppProfile.IsDev;

    /// <summary>Raised when an operation wants its progress checklist shown in its own window.</summary>
    public event Action<OperationProgressViewModel>? OperationStarted;

    /// <summary>Raised when the emulator page wants its new-device form shown as a modal dialog.</summary>
    public event Action<EmulatorsViewModel>? CreateAvdRequested;

    /// <summary>Raised when the Home page wants its ANDROID_HOME editor shown as a modal dialog.</summary>
    public event Action<HomeViewModel>? SetAndroidHomeRequested;

    /// <summary>Raised when the Home page wants its PATH-change confirmation shown as a modal dialog.</summary>
    public event Action<HomeViewModel>? ConfirmPathChangeRequested;

    /// <summary>Raised when a device's debug view should open in its own non-blocking window.</summary>
    public event Action<DebugViewModel>? DebugRequested;

    /// <summary>Window title for a session: the product name plus the dev badge.</summary>
    public static string TitleFor() => "Emuwren" + AppProfile.DisplaySuffix;

    public MainWindowViewModel(AppServices services)
    {
        _nav = new Navigator();

        var home = new HomeViewModel(services, _nav);
        var sdk = new SdkViewModel(services, _nav);
        var emulators = new EmulatorsViewModel(services, _nav);
        var teardown = new TeardownViewModel(services, _nav);
        Settings = new SettingsViewModel(services);
        About = new AboutViewModel();

        _nav.Configure(Navigate, home, sdk, emulators, Settings);

        // Settings + About are navigable (so they get active-state highlighting) but live in the
        // bottom nav slot rather than the workflow list, so they're not in NavItems.
        Pages = [home, sdk, emulators, teardown, Settings, About];
        NavItems =
        [
            home,
            new NavHeaderViewModel("Manage"),
            sdk,
            new NavHeaderViewModel("Run"),
            emulators,
            // Its own section at the bottom, away from the everyday pages — it undoes setup and can't
            // put anything back.
            new NavHeaderViewModel("Danger", isDanger: true),
            teardown,
        ];

        // Land on Home — the status front door.
        _currentPage = home;
        home.IsActive = true;

        // Any page that wants to raise a progress window routes it through the shell.
        foreach (var page in Pages)
            if (page is IOperationHost host)
                host.OperationStarted += modal => OperationStarted?.Invoke(modal);

        // The emulator page raises its create dialog and debug windows the same way — through the shell, so
        // it needn't know a window exists.
        emulators.CreateRequested += () => CreateAvdRequested?.Invoke(emulators);
        emulators.DebugRequested += debug => DebugRequested?.Invoke(debug);

        // Home raises its ANDROID_HOME editor and PATH-change confirmation as modal dialogs through the
        // shell, same as the above.
        home.EditAndroidHomeRequested += () => SetAndroidHomeRequested?.Invoke(home);
        home.ConfirmPathChangeRequested += () => ConfirmPathChangeRequested?.Invoke(home);

        _ = CheckForUpdatesAsync();
    }

    [RelayCommand]
    private void Navigate(PageViewModel page) => CurrentPage = page;

    [RelayCommand]
    private void DismissUpdateNotice() => UpdateNotice = null;

    partial void OnCurrentPageChanged(PageViewModel value)
    {
        foreach (var page in Pages)
            page.IsActive = ReferenceEquals(page, value);
    }

    async Task CheckForUpdatesAsync() => UpdateNotice = await UpdateChecker.CheckAsync();
}

/// <summary>
/// A page that runs long operations and wants their checklist shown in the shell's progress window.
/// The shell subscribes on construction, so a page needn't know a window exists.
/// </summary>
public interface IOperationHost
{
    event Action<OperationProgressViewModel> OperationStarted;
}
