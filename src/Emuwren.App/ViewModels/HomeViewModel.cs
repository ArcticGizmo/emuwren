using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Cli;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;
using Emuwren.Core.Sdk;
using Emuwren.Core.Setup;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The front door, as a guided setup flow: a numbered list of steps — Java, install the CLI, install
/// platform-tools + emulator, add a system image, set <c>ANDROID_HOME</c>, put platform-tools on the
/// <c>PATH</c> — each knowing whether it's done, is the next thing to do, or is still blocked by an earlier
/// one. The steps are built by <see cref="SetupService"/> from the same doctor checks the old flat dashboard
/// used, folded beneath the step that owns them so nothing is lost.
///
/// Both environment edits are still confirmed before they're applied (the ANDROID_HOME editor and the PATH
/// before/after), and the two install actions run through the shared progress checklist.
/// </summary>
public partial class HomeViewModel : PageViewModel, IOperationHost
{
    readonly AppServices _services;
    readonly Navigator _nav;

    public override string Title => "Home";

    public event Action<OperationProgressViewModel>? OperationStarted;

    /// <summary>Raised when the ANDROID_HOME editor should open as its own modal dialog.</summary>
    public event Action? EditAndroidHomeRequested;

    /// <summary>Raised when the PATH-change confirmation should open as its own modal dialog.</summary>
    public event Action? ConfirmPathChangeRequested;

    /// <summary>Raised when the "choose a system image" picker should open as its own modal dialog.</summary>
    public event Action? RecommendSystemImageRequested;

    /// <summary>Raised when the doctor report should open in its own non-blocking window.</summary>
    public event Action<DoctorViewModel>? DoctorRequested;

    /// <summary>
    /// Raised after every refresh with whether platform-tools + emulator are installed — the shell reveals
    /// the SDK manager in the nav from this. It carries the authoritative answer (which falls back to the
    /// CLI's own SDK path when ANDROID_HOME isn't set), rather than the shell's own cheap estimate.
    /// </summary>
    public event Action<bool>? EssentialsInstalledChanged;

    /// <summary>
    /// Opens a folder picker, supplied by the view (the VM has no business knowing about windows).
    /// Returns the chosen path, or null if cancelled.
    /// </summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>The guided steps, in order, with the hidden ones already dropped and numbers assigned.</summary>
    public ObservableCollection<SetupStepViewModel> Steps { get; } = [];

    [ObservableProperty] private bool _isRefreshing;

    /// <summary>The last thing an action did, shown under the steps. Cleared on refresh.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private bool _messageIsError;

    public bool HasMessage => Message.Length > 0;

    /// <summary>Summary line above the steps, e.g. "Everything's set up".</summary>
    [ObservableProperty] private string _summary = "Checking…";

    // --- ANDROID_HOME editor ---

    [ObservableProperty] private bool _isEditingAndroidHome;
    [ObservableProperty] private string _androidHomeInput = "";

    /// <summary>Where the suggestion came from, so the user knows why that path is pre-filled.</summary>
    [ObservableProperty] private string _androidHomeHint = "";

    /// <summary>
    /// Write <c>ANDROID_HOME</c> for every user instead of just this one. Off by default, because the
    /// user-scope write needs no elevation — turning it on means a UAC prompt.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveAndroidHomeLabel), nameof(AndroidHomeScopeHint))]
    private bool _setAndroidHomeForEveryone;

    public string SaveAndroidHomeLabel => SetAndroidHomeForEveryone ? "Save for everyone…" : "Save";

    /// <summary>Explains the consequence of the scope choice, including that Windows will ask.</summary>
    public string AndroidHomeScopeHint => SetAndroidHomeForEveryone
        ? "Writes the machine-wide value, so every account on this PC sees it. Windows will ask for administrator rights."
        : "Writes your user's value only — no administrator rights needed. It takes precedence over any machine-wide value.";

    // --- PATH change confirmation ---

    [ObservableProperty] private bool _isConfirmingPathChange;
    [ObservableProperty] private string _pathBefore = "";
    [ObservableProperty] private string _pathAfter = "";
    [ObservableProperty] private string _pathChangeHeading = "";

    /// <summary>The before/after PATH as an aligned, line-by-line diff — one row per entry, the added (or
    /// removed) line standing alone on its side. Rebuilt whenever <see cref="PathAfter"/> is set.</summary>
    public ObservableCollection<PathDiffRow> PathDiffRows { get; } = [];

    partial void OnPathAfterChanged(string value)
    {
        PathDiffRows.Clear();
        foreach (var row in PathDiff.Between(PathBefore, PathAfter))
            PathDiffRows.Add(row);
    }

    PathChange? _pendingPathChange;

    // --- System-image picker (step 4) ---

    /// <summary>True while the "choose a system image" modal is open.</summary>
    [ObservableProperty] private bool _isChoosingImage;

    /// <summary>True while the catalogue is being read for the picker.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmImage), nameof(ShowImageLoading))]
    private bool _isLoadingImages;

    /// <summary>A status/error line shown inside the picker.</summary>
    [ObservableProperty] private string _imageChoiceMessage = "";

    /// <summary>The API levels a starter image can be installed for, newest first.</summary>
    public ObservableCollection<string> ApiChoices { get; } = [];

    /// <summary>True once there's at least one API level to choose — the dropdown appears only then.</summary>
    public bool HasApiChoices => ApiChoices.Count > 0;

    /// <summary>Show the spinner while fetching and there's nothing to choose from yet. Once options land
    /// (from the cache or the live fetch), the dropdown replaces it, even if a refresh is still running.</summary>
    public bool ShowImageLoading => IsLoadingImages && !HasApiChoices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmImage))]
    private string? _selectedApi;

    /// <summary>The packages the current choice would install, for the "will install:" preview.</summary>
    public ObservableCollection<string> PackagesToInstall { get; } = [];

    public bool CanConfirmImage => !IsLoadingImages && PackagesToInstall.Count > 0;

    SdkCatalog? _imageCatalog;

    public HomeViewModel(AppServices services, Navigator nav)
    {
        _services = services;
        _nav = nav;

        // Any state change elsewhere (an SDK install adding platform-tools) invalidates the flow.
        _services.StateChanged += () => _ = RefreshAsync();
        _ = RefreshAsync();
    }

    protected override void OnActivated() => _ = RefreshAsync();

    /// <summary>Rebuild the guided flow off the UI thread.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            var plan = await AppServices.RunAsync(() => _services.Setup.Run());

            Steps.Clear();
            var number = 0;
            foreach (var step in plan.Visible)
                Steps.Add(new SetupStepViewModel(step, ++number, step.Id == plan.CurrentStepId));

            NavCount = plan.OutstandingCount;
            Summary = plan.AllClear
                ? "You're all set up — every step is done."
                : plan.OutstandingCount == 1
                    ? "One step left to finish setting up."
                    : $"{plan.OutstandingCount} steps left to finish setting up.";

            // Pre-fill the ANDROID_HOME editor from the effective value or the CLI's own SDK path.
            var report = plan.Report;
            AndroidHomeInput = report.Environment.AndroidHome ?? report.SuggestedAndroidHome ?? "";
            AndroidHomeHint = report.Environment.AndroidHome is null && report.SuggestedAndroidHome is { Length: > 0 }
                ? "Pre-filled with the SDK path the Android CLI is already using."
                : "";

            // Tell the shell whether the SDK manager belongs in the nav — the authoritative answer, which
            // sees packages installed under the CLI's SDK even before ANDROID_HOME is set.
            EssentialsInstalledChanged?.Invoke(plan.EssentialsInstalled);
        }
        catch (Exception ex)
        {
            Fail($"Couldn't check your setup: {ex.Message}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Open the doctor report — the full text of every check plus which SDK folder the install steps probed,
    /// for when a step won't tick and the reason isn't on screen.
    /// </summary>
    [RelayCommand]
    private void OpenDoctor()
    {
        var doctor = new DoctorViewModel(_services);
        DoctorRequested?.Invoke(doctor);
        _ = doctor.RunCommand.ExecuteAsync(null);
    }

    /// <summary>Run a step's offered action.</summary>
    [RelayCommand]
    private async Task ActAsync(SetupStepViewModel? row)
    {
        if (row is null || !row.CanAct) return;

        switch (row.Step.Action)
        {
            case SetupAction.InstallCli:
                await InstallCliAsync(row);
                break;
            case SetupAction.UpdateCli:
                await UpdateCliAsync(row);
                break;
            case SetupAction.InstallPlatformTools:
                await InstallPlatformToolsAsync(row);
                break;
            case SetupAction.RecommendSystemImage:
                BeginChooseImage();
                break;
            case SetupAction.SetAndroidHome:
                BeginEditAndroidHome();
                break;
            case SetupAction.AddPlatformToolsToPath:
                BeginPathChange(add: true);
                break;
            case SetupAction.RemovePlatformToolsFromPath:
                BeginPathChange(add: false);
                break;
        }
    }

    // --- Install / update the CLI ---

    /// <summary>Step id for the first-run warm-up the VM runs after a successful install (see below).</summary>
    const string PrepareCliStep = "install:prepare";

    async Task InstallCliAsync(SetupStepViewModel row)
    {
        var modal = new OperationProgressViewModel("Installing the Android CLI");
        // Append a first-run warm-up to the installer's own checklist — see the step below for why.
        modal.Load([.. AndroidCliInstaller.Plan(),
            new OperationStep(PrepareCliStep, "Prepare the CLI for first use")]);
        OperationStarted?.Invoke(modal);

        row.IsBusy = true;
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var outcome = await AppServices.RunAsync(() => _services.Cli.Installer.Install(progress));

            if (outcome.Succeeded)
            {
                // The first time anything runs the freshly-installed CLI, it downloads its bundled runtime
                // (a JRE plus a ~50 MB jar) — slow, and it happens whatever touches the CLI first. Trigger it
                // here, inside the modal where waiting is expected, and cache the result: otherwise it lands
                // on the Home refresh below, which then hangs for a long time showing the old "not installed"
                // state. `ReadInfo` runs `android info` and caches it, so that refresh is instant instead.
                modal.Apply(new OperationStepProgress(PrepareCliStep, OperationStepState.Running));
                await AppServices.RunAsync(() => _services.Cli.ReadInfo());
                modal.Apply(new OperationStepProgress(PrepareCliStep, OperationStepState.Done));

                modal.Finish(outcome.Message, OperationStepState.Done);
                // Discovery re-reads the stored PATH on every attempt, so the newly-installed CLI is
                // found straight away even though this process's own PATH is stale.
                Note(outcome.Message);
                _services.NotifyStateChanged();
            }
            else
            {
                modal.Finish(outcome.Message, OperationStepState.Error);
                Fail(outcome.Message);
            }
        }
        catch (Exception ex)
        {
            modal.Finish($"Couldn't install it: {ex.Message}", OperationStepState.Error);
            Fail($"Couldn't install the Android CLI: {ex.Message}");
        }
        finally
        {
            row.IsBusy = false;
            await RefreshAsync();
        }
    }

    async Task UpdateCliAsync(SetupStepViewModel row)
    {
        row.IsBusy = true;
        try
        {
            Note(await AppServices.RunAsync(() => _services.Cli.Update()));
        }
        catch (Exception ex)
        {
            Fail($"Couldn't update the Android CLI: {ex.Message}");
        }
        finally
        {
            row.IsBusy = false;
            await RefreshAsync();
        }
    }

    // --- Install platform-tools + emulator (step 3) ---

    /// <summary>The two packages nothing else works without — see <see cref="SdkPackage.EssentialPaths"/>.</summary>
    static readonly string[] EssentialPackages = ["platform-tools", "emulator"];

    async Task InstallPlatformToolsAsync(SetupStepViewModel row)
    {
        var modal = new OperationProgressViewModel("Installing platform-tools and the emulator");
        modal.Load(SdkService.PlanInstall(EssentialPackages));
        OperationStarted?.Invoke(modal);

        row.IsBusy = true;
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var result = await AppServices.RunAsync(() => _services.Sdk.Install(EssentialPackages, progress));

            modal.Finish(result.Message, result.Succeeded ? OperationStepState.Done : OperationStepState.Error);
            if (result.Succeeded) Note(result.Message); else Fail(result.Message);
        }
        catch (Exception ex)
        {
            modal.Finish($"Couldn't install them: {ex.Message}", OperationStepState.Error);
            Fail($"Couldn't install platform-tools and the emulator: {ex.Message}");
        }
        finally
        {
            row.IsBusy = false;
            // Unblocks the SDK nav tab and the later steps.
            await RefreshAsync();
            _services.NotifyStateChanged();
        }
    }

    // --- Choose a starter system image (step 4) ---

    void BeginChooseImage()
    {
        Message = "";
        IsChoosingImage = true;
        ImageChoiceMessage = "";
        ApiChoices.Clear();
        PackagesToInstall.Clear();
        SelectedApi = null;
        _imageCatalog = null;
        NotifyApiChoicesChanged();
        // The picker lives in its own modal dialog, raised by the shell.
        RecommendSystemImageRequested?.Invoke();
        _ = LoadImageChoicesAsync();
    }

    /// <summary>
    /// Read the catalogue for the picker: the cached copy first so a choice appears instantly, then a live
    /// listing behind it. The same fetch <see cref="SdkViewModel"/> does — kept out of the page load so
    /// opening Home never touches the network.
    /// </summary>
    async Task LoadImageChoicesAsync()
    {
        IsLoadingImages = true;
        ImageChoiceMessage = "";

        var settings = _services.Settings.Get();
        try
        {
            var cached = await AppServices.RunAsync(
                () => _services.SdkCache.Read(settings.Channel, settings.SdkPathOverride));
            if (cached is not null && _imageCatalog is null) ShowImageCatalog(cached.Catalog);

            var live = await AppServices.RunAsync(() =>
            {
                var fresh = _services.Sdk.List();
                _services.SdkCache.Write(fresh, settings.Channel, settings.SdkPathOverride, DateTimeOffset.Now);
                return fresh;
            });
            ShowImageCatalog(live);
        }
        catch (Exception ex)
        {
            if (_imageCatalog is null)
                ImageChoiceMessage = ex is AndroidCliMissingException
                    ? "The Android CLI isn't installed yet — go back and install it first."
                    : $"Couldn't read the package list: {ex.Message}";
        }
        finally
        {
            IsLoadingImages = false;
        }
    }

    void ShowImageCatalog(SdkCatalog catalog)
    {
        _imageCatalog = catalog;

        var previous = SelectedApi;
        var levels = RecommendedImage.AvailableApiLevels(catalog);

        ApiChoices.Clear();
        foreach (var level in levels) ApiChoices.Add(level);
        NotifyApiChoicesChanged();

        if (levels.Count == 0)
        {
            ImageChoiceMessage = "The catalogue has no Google APIs x86_64 images to offer.";
            SelectedApi = null;
            return;
        }

        // Keep the user's pick across the cached→live swap, else default to the newest.
        SelectedApi = previous is { } p && ApiChoices.Contains(p) ? p : levels[0];
    }

    /// <summary>ApiChoices is an ObservableCollection, so the computed flags over it need a manual nudge.</summary>
    void NotifyApiChoicesChanged()
    {
        OnPropertyChanged(nameof(HasApiChoices));
        OnPropertyChanged(nameof(ShowImageLoading));
    }

    partial void OnSelectedApiChanged(string? value)
    {
        PackagesToInstall.Clear();
        if (_imageCatalog is not { } catalog || value is not { Length: > 0 }) return;

        foreach (var path in RecommendedImage.PackagesFor(catalog, value).All)
            PackagesToInstall.Add(path);

        OnPropertyChanged(nameof(CanConfirmImage));
    }

    [RelayCommand]
    private void CancelChooseImage() => IsChoosingImage = false;

    [RelayCommand]
    private async Task ConfirmChooseImageAsync()
    {
        if (!CanConfirmImage) return;

        // Snapshot before the modal closes and the collection is cleared on the next open.
        var packages = PackagesToInstall.ToArray();
        var api = SelectedApi;
        IsChoosingImage = false;

        var modal = new OperationProgressViewModel($"Installing a starter SDK for API {api}");
        modal.Load(SdkService.PlanInstall(packages));
        OperationStarted?.Invoke(modal);

        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var result = await AppServices.RunAsync(() => _services.Sdk.Install(packages, progress));

            modal.Finish(result.Message, result.Succeeded ? OperationStepState.Done : OperationStepState.Error);
            if (result.Succeeded) Note(result.Message); else Fail(result.Message);
        }
        catch (Exception ex)
        {
            modal.Finish($"Couldn't install the starter SDK: {ex.Message}", OperationStepState.Error);
            Fail(ex.Message);
        }
        finally
        {
            await RefreshAsync();
            _services.NotifyStateChanged();
        }
    }

    // --- ANDROID_HOME ---

    void BeginEditAndroidHome()
    {
        Message = "";
        IsConfirmingPathChange = false;
        IsEditingAndroidHome = true;
        // The editor lives in its own modal dialog now, so a machine-environment edit is front-and-centre
        // rather than unfolding below the steps where it's easy to miss. The shell shows the window.
        EditAndroidHomeRequested?.Invoke();
    }

    [RelayCommand]
    private void CancelEditAndroidHome() => IsEditingAndroidHome = false;

    /// <summary>Open a folder picker and drop the result into the input.</summary>
    [RelayCommand]
    private async Task BrowseForAndroidHomeAsync()
    {
        if (PickFolder is null) return;
        if (await PickFolder() is { Length: > 0 } picked) AndroidHomeInput = picked;
    }

    [RelayCommand]
    private async Task SaveAndroidHomeAsync()
    {
        var path = AndroidHomeInput.Trim();
        var everyone = SetAndroidHomeForEveryone;

        try
        {
            // Refuse a path that isn't there. A typo'd ANDROID_HOME is worse than an unset one: every
            // tool downstream then fails in its own confusing way instead of saying "not configured".
            if (everyone)
            {
                // Raises UAC. Runs on a worker so the prompt doesn't block the UI thread.
                var result = await AppServices.RunAsync(
                    () => _services.Environment.SetAndroidHomeForEveryone(path));

                switch (result.Outcome)
                {
                    case ElevationOutcome.Declined:
                        // Not a failure — they were asked and said no.
                        Fail("You dismissed the administrator prompt, so nothing was changed. " +
                             "Untick “for everyone” to set it for just your user instead.");
                        return;

                    case ElevationOutcome.Failed:
                        Fail(result.Error ?? "Couldn't set ANDROID_HOME for everyone.");
                        return;

                    default:
                        if (result.ExitCode != 0)
                        {
                            Fail($"The elevated command exited {result.ExitCode}; ANDROID_HOME may not have been set.");
                            return;
                        }
                        break;
                }
            }
            else
            {
                await AppServices.RunAsync(() => _services.Environment.SetAndroidHome(path));
            }

            IsEditingAndroidHome = false;
            var scope = everyone ? "for everyone" : "for you";
            Note(_services.Environment.LooksLikeSdk(path)
                ? $"ANDROID_HOME set to {path} {scope}. Open a new terminal for it to take effect."
                : $"ANDROID_HOME set to {path} {scope} — but it doesn't look like an SDK. Double-check the path.");
            _services.NotifyStateChanged();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
        finally
        {
            await RefreshAsync();
        }
    }

    // --- PATH ---

    void BeginPathChange(bool add)
    {
        Message = "";
        IsEditingAndroidHome = false;
        try
        {
            var change = add
                ? _services.Environment.PreviewAddPlatformTools()
                : _services.Environment.PreviewRemovePlatformTools();

            if (!change.Changes)
            {
                Note(add
                    ? "platform-tools is already on your PATH — nothing to do."
                    : "platform-tools isn't on your PATH — nothing to remove.");
                return;
            }

            _pendingPathChange = change;
            PathBefore = change.Before;
            PathAfter = change.After;
            PathChangeHeading = add
                ? $"Add {EnvironmentService.PlatformToolsEntry} to your user PATH?"
                : "Remove platform-tools from your user PATH?";
            IsConfirmingPathChange = true;
            // Shown as its own modal dialog, same as the ANDROID_HOME editor — a PATH edit shouldn't unfold
            // below the steps where it's easy to miss. The shell shows the window.
            ConfirmPathChangeRequested?.Invoke();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    [RelayCommand]
    private void CancelPathChange()
    {
        _pendingPathChange = null;
        IsConfirmingPathChange = false;
    }

    [RelayCommand]
    private async Task ConfirmPathChangeAsync()
    {
        if (_pendingPathChange is not { } change) return;
        var adding = change.After.Length > change.Before.Length;

        IsConfirmingPathChange = false;
        _pendingPathChange = null;

        try
        {
            await AppServices.RunAsync(() =>
            {
                if (adding) _services.Environment.AddPlatformToolsToPath();
                else _services.Environment.RemovePlatformToolsFromPath();
            });

            Note(adding
                ? "Added to your PATH. Open a new terminal for it to take effect — already-running ones keep the old PATH."
                : "Removed from your PATH. Open a new terminal for it to take effect.");
            _services.NotifyStateChanged();
        }
        catch (Exception ex)
        {
            Fail($"Couldn't change your PATH: {ex.Message}");
        }
        finally
        {
            await RefreshAsync();
        }
    }

    /// <summary>Jump to the SDK page — offered when platform-tools isn't installed at all.</summary>
    [RelayCommand]
    private void GoToSdk() => _nav.GoToSdk();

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
