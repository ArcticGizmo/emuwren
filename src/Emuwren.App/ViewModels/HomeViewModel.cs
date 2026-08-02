using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Cli;
using Emuwren.Core.Doctor;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The front door: a status dashboard over the machine's Android setup — is the CLI installed, is
/// <c>ANDROID_HOME</c> set and pointing at a real SDK, is <c>platform-tools</c> on the user <c>PATH</c>,
/// is adb there — each with the fix beside it.
///
/// Both environment fixes are confirmed before they're applied. Setting <c>ANDROID_HOME</c> shows the path
/// it's about to write (pre-filled from what the CLI itself reports), and a <c>PATH</c> change shows the
/// before and after in full. Editing somebody's environment behind a single unlabelled button is not on,
/// even when the edit is safe and reversible.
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

    /// <summary>
    /// Opens a folder picker, supplied by the view (the VM has no business knowing about windows).
    /// Returns the chosen path, or null if cancelled.
    /// </summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    public ObservableCollection<DoctorCheckViewModel> Checks { get; } = [];

    [ObservableProperty] private bool _isRefreshing;

    /// <summary>The last thing an action did, shown under the checks. Cleared on refresh.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private bool _messageIsError;

    public bool HasMessage => Message.Length > 0;

    /// <summary>Summary line above the checks, e.g. "Everything's set up".</summary>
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

    PathChange? _pendingPathChange;

    public HomeViewModel(AppServices services, Navigator nav)
    {
        _services = services;
        _nav = nav;

        // Any state change elsewhere (an SDK install adding platform-tools) invalidates these checks.
        _services.StateChanged += () => _ = RefreshAsync();
        _ = RefreshAsync();
    }

    protected override void OnActivated() => _ = RefreshAsync();

    /// <summary>Re-run every check off the UI thread.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            var report = await AppServices.RunAsync(() => _services.Doctor.Run());

            Checks.Clear();
            foreach (var check in report.Checks)
                Checks.Add(new DoctorCheckViewModel(check));

            NavCount = report.ProblemCount;
            Summary = report.AllClear
                ? "Everything's set up."
                : $"{report.ProblemCount} thing{(report.ProblemCount == 1 ? "" : "s")} need attention.";

            AndroidHomeInput = report.Environment.AndroidHome
                ?? report.SuggestedAndroidHome
                ?? "";
            AndroidHomeHint = report.Environment.AndroidHome is null && report.SuggestedAndroidHome is { Length: > 0 }
                ? "Pre-filled with the SDK path the Android CLI is already using."
                : "";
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

    /// <summary>Run a row's offered fix.</summary>
    [RelayCommand]
    private async Task FixAsync(DoctorCheckViewModel? row)
    {
        if (row is null || !row.CanFix) return;

        switch (row.Fix)
        {
            case CheckFix.InstallCli:
                await InstallCliAsync(row);
                break;
            case CheckFix.UpdateCli:
                await UpdateCliAsync(row);
                break;
            case CheckFix.SetAndroidHome:
                BeginEditAndroidHome();
                break;
            case CheckFix.AddPlatformToolsToPath:
                BeginPathChange(add: !row.FixIsUndo);
                break;
        }
    }

    // --- Install / update the CLI ---

    async Task InstallCliAsync(DoctorCheckViewModel row)
    {
        var modal = new OperationProgressViewModel("Installing the Android CLI");
        modal.Load(AndroidCliInstaller.Plan());
        OperationStarted?.Invoke(modal);

        row.IsBusy = true;
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var outcome = await AppServices.RunAsync(() => _services.Cli.Installer.Install(progress));

            modal.Finish(outcome.Message,
                outcome.Succeeded ? OperationStepState.Done : OperationStepState.Error);

            if (outcome.Succeeded)
            {
                // Discovery re-reads the stored PATH on every attempt, so the newly-installed CLI is
                // found straight away even though this process's own PATH is stale.
                Note(outcome.Message);
                _services.NotifyStateChanged();
            }
            else
            {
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

    async Task UpdateCliAsync(DoctorCheckViewModel row)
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

    // --- ANDROID_HOME ---

    void BeginEditAndroidHome()
    {
        Message = "";
        IsConfirmingPathChange = false;
        IsEditingAndroidHome = true;
        // The editor lives in its own modal dialog now, so a machine-environment edit is front-and-centre
        // rather than unfolding below the checks where it's easy to miss. The shell shows the window.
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
            // below the checks where it's easy to miss. The shell shows the window.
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
