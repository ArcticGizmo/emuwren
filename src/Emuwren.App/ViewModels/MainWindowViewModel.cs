using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

    readonly AppServices _services;

    // Held so the nav can be rebuilt as state changes — the SDK manager only appears once platform-tools
    // and the emulator are installed.
    readonly HomeViewModel _home;
    readonly SdkViewModel _sdk;
    readonly EmulatorsViewModel _emulators;
    readonly ProjectsViewModel _projects;
    readonly TeardownViewModel _teardown;

    /// <summary>Whether the SDK manager belongs in the nav — platform-tools + emulator installed.</summary>
    bool _sdkUnlocked;

    /// <summary>The navigable pages, in workflow order.</summary>
    public IReadOnlyList<PageViewModel> Pages { get; }

    /// <summary>
    /// Left-nav rows: page entries interleaved with section headers ("Manage" / "Run"). Observable, and
    /// rebuilt on state changes, because the "Manage" section (the SDK manager) is hidden until
    /// platform-tools and the emulator are installed — the full 600-package catalogue is noise before then,
    /// and Home installs the essentials for you.
    /// </summary>
    public ObservableCollection<object> NavItems { get; } = [];

    /// <summary>The Settings page — pinned to the bottom of the nav, outside the workflow sequence.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>The About page — pinned to the bottom of the nav, outside the workflow sequence.</summary>
    public AboutViewModel About { get; }

    [ObservableProperty] private PageViewModel _currentPage;

    /// <summary>
    /// The version a newer release offers, or null. Drives the blue "Update to v…" button above Settings —
    /// a notification affordance that routes to About, where the download / install / restart actually
    /// happens (applying stays explicit and user-driven).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateButtonLabel))]
    private string? _availableVersion;

    public bool HasUpdate => AvailableVersion is { Length: > 0 };

    public string UpdateButtonLabel => $"Update to v{AvailableVersion}";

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

    /// <summary>Raised when the Home page wants its "add a system image" picker shown as a modal dialog.</summary>
    public event Action<HomeViewModel>? RecommendSystemImageRequested;

    /// <summary>Raised when a device's debug view should open in its own non-blocking window.</summary>
    public event Action<DebugViewModel>? DebugRequested;

    /// <summary>Raised when the Home page wants the doctor report shown in its own non-blocking window.</summary>
    public event Action<DoctorViewModel>? DoctorRequested;

    /// <summary>Window title for a session: the product name plus the dev badge.</summary>
    public static string TitleFor() => "Emuwren" + AppProfile.DisplaySuffix;

    public MainWindowViewModel(AppServices services)
    {
        _services = services;
        _nav = new Navigator();

        _home = new HomeViewModel(services, _nav);
        _sdk = new SdkViewModel(services, _nav);
        _emulators = new EmulatorsViewModel(services, _nav);
        _projects = new ProjectsViewModel(services, _nav);
        _teardown = new TeardownViewModel(services, _nav);
        Settings = new SettingsViewModel(services);
        About = new AboutViewModel();

        _nav.Configure(Navigate, _home, _sdk, _emulators, _projects, Settings);

        // Settings + About are navigable (so they get active-state highlighting) but live in the
        // bottom nav slot rather than the workflow list, so they're not in NavItems.
        Pages = [_home, _sdk, _emulators, _projects, _teardown, Settings, About];

        // Seed the nav from the cheap ANDROID_HOME-bound estimate so an already-set-up machine shows the SDK
        // manager immediately; Home's first refresh then confirms it (and covers the case where the packages
        // are under the CLI's own SDK with ANDROID_HOME not yet set).
        _sdkUnlocked = _services.PlatformToolsAndEmulatorInstalled;
        RebuildNav();

        // Land on Home — the status front door.
        _currentPage = _home;
        _home.IsActive = true;

        // Any page that wants to raise a progress window routes it through the shell.
        foreach (var page in Pages)
            if (page is IOperationHost host)
                host.OperationStarted += modal => OperationStarted?.Invoke(modal);

        // The emulator page raises its create dialog and debug windows the same way — through the shell, so
        // it needn't know a window exists.
        _emulators.CreateRequested += () => CreateAvdRequested?.Invoke(_emulators);
        _emulators.DebugRequested += debug => DebugRequested?.Invoke(debug);

        // Home raises its ANDROID_HOME editor, PATH-change confirmation and system-image picker as modal
        // dialogs through the shell, same as the above.
        _home.EditAndroidHomeRequested += () => SetAndroidHomeRequested?.Invoke(_home);
        _home.ConfirmPathChangeRequested += () => ConfirmPathChangeRequested?.Invoke(_home);
        _home.RecommendSystemImageRequested += () => RecommendSystemImageRequested?.Invoke(_home);
        _home.DoctorRequested += doctor => DoctorRequested?.Invoke(doctor);

        // Home's refresh carries the authoritative answer (it sees packages under the CLI's own SDK before
        // ANDROID_HOME is set); the shell's own StateChanged handler is the fast, synchronous estimate for
        // the common ANDROID_HOME-set case. Either can flip the nav.
        _home.EssentialsInstalledChanged += SetSdkUnlocked;
        _services.StateChanged += OnStateChanged;

        _ = CheckForUpdatesAsync();

        // Warm the Android CLI's bundled JRE in the background now, so the first time the user opens the SDK
        // page (or anything else that shells out) it doesn't meet the cold-start wait. Fire-and-forget: it's
        // a courtesy that no-ops when the CLI isn't installed yet.
        _ = AppServices.RunAsync(() => _services.Cli.Warm());
    }

    // Installing (or tearing down) the essentials flips whether the SDK manager belongs in the nav.
    // StateChanged is raised from view-model continuations, which resume on the UI thread, so mutating the
    // bound collection here is safe.
    void OnStateChanged() => SetSdkUnlocked(_services.PlatformToolsAndEmulatorInstalled);

    void SetSdkUnlocked(bool unlocked)
    {
        if (unlocked == _sdkUnlocked && NavItems.Count > 0) return;
        _sdkUnlocked = unlocked;
        RebuildNav();
    }

    /// <summary>
    /// Rebuild the nav rows. The "Manage" section holding the SDK manager is present only once
    /// platform-tools and the emulator are installed (see <see cref="_sdkUnlocked"/>).
    /// </summary>
    void RebuildNav()
    {
        NavItems.Clear();
        NavItems.Add(_home);
        // "Manage" always holds Projects; the SDK manager joins it only once platform-tools and the emulator
        // are installed (the full 600-package catalogue is noise before then).
        NavItems.Add(new NavHeaderViewModel("Manage"));
        if (_sdkUnlocked) NavItems.Add(_sdk);
        NavItems.Add(_projects);
        NavItems.Add(new NavHeaderViewModel("Run"));
        NavItems.Add(_emulators);
        // Its own section at the bottom, away from the everyday pages — it undoes setup and can't
        // put anything back.
        NavItems.Add(new NavHeaderViewModel("Danger", isDanger: true));
        NavItems.Add(_teardown);

        // If the SDK page was showing and just got hidden (a teardown removed the essentials), don't strand
        // the user on a page that's no longer in the nav.
        if (!_sdkUnlocked && ReferenceEquals(CurrentPage, _sdk))
            Navigate(_home);
    }

    [RelayCommand]
    private void Navigate(PageViewModel page) => CurrentPage = page;

    /// <summary>Take the user to About, where the update is downloaded, installed, and the app restarts.
    /// Kicks its check on arrival so the Install button is one click away.</summary>
    [RelayCommand]
    private async Task ShowUpdateAsync()
    {
        CurrentPage = About;
        if (About.CheckForUpdatesCommand.CanExecute(null))
            await About.CheckForUpdatesCommand.ExecuteAsync(null);
    }

    partial void OnCurrentPageChanged(PageViewModel value)
    {
        foreach (var page in Pages)
            page.IsActive = ReferenceEquals(page, value);
    }

    async Task CheckForUpdatesAsync()
    {
        var result = await UpdateChecker.CheckDetailedAsync();
        if (result.Availability == UpdateAvailability.Available)
            AvailableVersion = result.AvailableVersion;
    }
}

/// <summary>
/// A page that runs long operations and wants their checklist shown in the shell's progress window.
/// The shell subscribes on construction, so a page needn't know a window exists.
/// </summary>
public interface IOperationHost
{
    event Action<OperationProgressViewModel> OperationStarted;
}
