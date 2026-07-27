using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Cli;
using Emuwren.Core.Operations;
using Emuwren.Core.Sdk;
using Emuwren.Core.Settings;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The SDK package manager: the CLI's catalogue grouped by category and API level, searchable and
/// filterable, with install / remove / update driven through the progress checklist.
/// </summary>
/// <remarks>
/// The catalogue is fetched once and then filtered in memory. Reading it means <c>android sdk list --all</c>,
/// which fetches the whole repository index over the network and takes seconds — far too slow to re-run on
/// every keystroke, and unreasonable to re-run merely because the user navigated back to this page.
/// Refreshing is explicit, and automatic after an operation that changes what's installed.
/// </remarks>
public partial class SdkViewModel : PageViewModel, IOperationHost
{
    readonly AppServices _services;
    readonly Navigator _nav;

    /// <summary>Selected package paths, kept outside the rows so a tick survives re-filtering.</summary>
    readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);

    SdkCatalog? _catalog;

    public override string Title => "SDK";

    public event Action<OperationProgressViewModel>? OperationStarted;

    public ObservableCollection<SdkListItem> Rows { get; } = [];

    /// <summary>Category choices, with "All" first. Rebuilt when the catalogue loads.</summary>
    public ObservableCollection<string> CategoryChoices { get; } = [AllCategories];

    /// <summary>API-level choices, with "All" first.</summary>
    public ObservableCollection<string> ApiChoices { get; } = [AllApis];

    public const string AllCategories = "All categories";
    public const string AllApis = "All API levels";

    // --- Query state. Each setter re-derives the rows, which is cheap (in-memory over ~600 items). ---

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private SdkFilter _filter = SdkFilter.All;
    [ObservableProperty] private string _selectedCategory = AllCategories;
    [ObservableProperty] private string _selectedApi = AllApis;

    /// <summary>Bound by the filter buttons, since a XAML radio group can't bind an enum directly.</summary>
    public bool FilterAll { get => Filter == SdkFilter.All; set { if (value) Filter = SdkFilter.All; } }
    public bool FilterInstalled { get => Filter == SdkFilter.Installed; set { if (value) Filter = SdkFilter.Installed; } }
    public bool FilterNotInstalled { get => Filter == SdkFilter.NotInstalled; set { if (value) Filter = SdkFilter.NotInstalled; } }
    public bool FilterUpdatable { get => Filter == SdkFilter.Updatable; set { if (value) Filter = SdkFilter.Updatable; } }

    // --- Status ---

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private bool _messageIsError;

    public bool HasMessage => Message.Length > 0;

    /// <summary>"600 packages · 6 installed · 2 updatable", or the loading/error state.</summary>
    [ObservableProperty] private string _summary = "Not loaded yet.";

    /// <summary>Count of ticked packages — drives the action buttons' labels and enabled state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(InstallLabel), nameof(RemoveLabel))]
    private int _selectedCount;

    public bool HasSelection => SelectedCount > 0;

    public string InstallLabel => SelectedCount switch
    {
        0 => "Install",
        1 => "Install 1",
        _ => $"Install {SelectedCount}",
    };

    public string RemoveLabel => SelectedCount switch
    {
        0 => "Remove",
        1 => "Remove 1",
        _ => $"Remove {SelectedCount}",
    };

    /// <summary>True when the catalogue has loaded and there's something to show.</summary>
    [ObservableProperty] private bool _hasCatalog;

    /// <summary>The channel the listing came from — shown so a canary catalogue isn't mistaken for stable.</summary>
    [ObservableProperty] private string _channelLabel = "";

    public SdkViewModel(AppServices services, Navigator nav)
    {
        _services = services;
        _nav = nav;
    }

    /// <summary>
    /// Load on first visit only. Re-reading a ~600-package index every time the user clicks back onto this
    /// page would make navigation feel broken; <see cref="RefreshCommand"/> is the way to re-read it.
    /// </summary>
    protected override void OnActivated()
    {
        if (_catalog is null && !IsLoading) _ = RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        Message = "";
        Summary = "Reading the package list — this fetches the whole repository index…";

        try
        {
            var catalog = await AppServices.RunAsync(() => _services.Sdk.List());
            _catalog = catalog;
            HasCatalog = true;

            RebuildChoices(catalog);
            ApplyQuery();

            NavCount = catalog.UpdatableCount;
            ChannelLabel = _services.Settings.Get().Channel switch
            {
                SdkChannel.Beta => "beta channel",
                SdkChannel.Canary => "canary channel",
                _ => "",
            };
        }
        catch (AndroidCliMissingException)
        {
            HasCatalog = false;
            Summary = "The Android CLI isn't installed, so there's no package list to read.";
            Fail("Install the Android CLI from Home first.");
        }
        catch (SdkListUnreadableException ex)
        {
            // Deliberately loud: an empty list would read as "you own no packages".
            HasCatalog = false;
            Summary = "Couldn't read the package list.";
            Fail(ex.Message);
        }
        catch (Exception ex)
        {
            HasCatalog = false;
            Summary = "Couldn't read the package list.";
            Fail(ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    void RebuildChoices(SdkCatalog catalog)
    {
        var category = SelectedCategory;
        var api = SelectedApi;

        CategoryChoices.Clear();
        CategoryChoices.Add(AllCategories);
        foreach (var c in catalog.Categories) CategoryChoices.Add(c);

        ApiChoices.Clear();
        ApiChoices.Add(AllApis);
        foreach (var a in catalog.ApiLabels) ApiChoices.Add(a);

        // Keep the user's choices if they still exist after a refresh; otherwise fall back to "All".
        SelectedCategory = CategoryChoices.Contains(category) ? category : AllCategories;
        SelectedApi = ApiChoices.Contains(api) ? api : AllApis;
    }

    // Every query field re-derives the rows. Filtering is in-memory, so this is fast enough to run
    // per keystroke.
    partial void OnSearchChanged(string value) => ApplyQuery();
    partial void OnSelectedCategoryChanged(string value) => ApplyQuery();
    partial void OnSelectedApiChanged(string value) => ApplyQuery();

    partial void OnFilterChanged(SdkFilter value)
    {
        OnPropertyChanged(nameof(FilterAll));
        OnPropertyChanged(nameof(FilterInstalled));
        OnPropertyChanged(nameof(FilterNotInstalled));
        OnPropertyChanged(nameof(FilterUpdatable));
        ApplyQuery();
    }

    /// <summary>Rebuild <see cref="Rows"/> from the catalogue and the current query.</summary>
    void ApplyQuery()
    {
        if (_catalog is not { } catalog) return;

        var groups = catalog.Grouped(
            Search,
            Filter,
            SelectedCategory == AllCategories ? null : SelectedCategory,
            SelectedApi == AllApis ? null : SelectedApi);

        Rows.Clear();
        var shown = 0;
        foreach (var group in groups)
        {
            Rows.Add(new SdkGroupRowViewModel(group));
            foreach (var package in group.Packages)
            {
                var row = new SdkPackageRowViewModel(package)
                {
                    // Restore the tick — selection lives in _selected, not in the throwaway row objects.
                    IsSelected = _selected.Contains(package.Path),
                };
                row.PropertyChanged += OnRowPropertyChanged;
                Rows.Add(row);
                shown++;
            }
        }

        Summary = BuildSummary(catalog, shown);
    }

    string BuildSummary(SdkCatalog catalog, int shown)
    {
        var parts = new List<string>
        {
            shown == catalog.Packages.Count
                ? $"{catalog.Packages.Count} packages"
                : $"{shown} of {catalog.Packages.Count} packages",
            $"{catalog.InstalledCount} installed",
        };
        if (catalog.UpdatableCount > 0) parts.Add($"{catalog.UpdatableCount} updatable");
        if (ChannelLabel.Length > 0) parts.Add(ChannelLabel);
        return string.Join(" · ", parts);
    }

    void OnRowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SdkPackageRowViewModel.IsSelected)) return;
        if (sender is not SdkPackageRowViewModel row) return;

        if (row.IsSelected) _selected.Add(row.Path);
        else _selected.Remove(row.Path);

        SelectedCount = _selected.Count;
    }

    [RelayCommand]
    private void ClearSelection()
    {
        _selected.Clear();
        foreach (var row in Rows.OfType<SdkPackageRowViewModel>()) row.IsSelected = false;
        SelectedCount = 0;
    }

    /// <summary>Tick every package currently shown — the "select all these search results" action.</summary>
    [RelayCommand]
    private void SelectShown()
    {
        foreach (var row in Rows.OfType<SdkPackageRowViewModel>()) row.IsSelected = true;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        Search = "";
        SelectedCategory = AllCategories;
        SelectedApi = AllApis;
        Filter = SdkFilter.All;
    }

    // --- Operations ---

    [RelayCommand]
    private Task InstallSelectedAsync()
        => RunOperation("Installing SDK packages", SdkService.PlanInstall,
            (paths, progress) => _services.Sdk.Install(paths, progress));

    [RelayCommand]
    private Task RemoveSelectedAsync()
        => RunOperation("Removing SDK packages", SdkService.PlanRemove,
            (paths, progress) => _services.Sdk.Remove(paths, progress));

    /// <summary>Update everything installed — one call, since that's what the CLI offers.</summary>
    [RelayCommand]
    private async Task UpdateAllAsync()
    {
        if (IsBusy) return;

        var modal = new OperationProgressViewModel("Updating every installed package");
        modal.Load([new OperationStep(SdkService.StepApply, "Update installed packages"),
                    new OperationStep(SdkService.StepVerify, "Confirm what's installed")]);
        OperationStarted?.Invoke(modal);

        IsBusy = true;
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var result = await AppServices.RunAsync(() => _services.Sdk.Update(null, progress));

            modal.Finish(result.Message, result.Succeeded ? OperationStepState.Done : OperationStepState.Error);
            if (result.Succeeded) Note(result.Message); else Fail(result.Message);
        }
        catch (Exception ex)
        {
            modal.Finish($"Couldn't update: {ex.Message}", OperationStepState.Error);
            Fail(ex.Message);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
            _services.NotifyStateChanged();
        }
    }

    async Task RunOperation(
        string heading,
        Func<IReadOnlyList<string>, IReadOnlyList<OperationStep>> plan,
        Func<IReadOnlyList<string>, IProgress<OperationStepProgress>, SdkOperationResult> run)
    {
        if (IsBusy || _selected.Count == 0) return;

        // Snapshot the selection: the list is about to be rebuilt by the refresh, and the operation must
        // act on what was ticked when the user pressed the button.
        var paths = _selected.ToArray();

        var modal = new OperationProgressViewModel(heading);
        modal.Load(plan(paths));
        OperationStarted?.Invoke(modal);

        IsBusy = true;
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var result = await AppServices.RunAsync(() => run(paths, progress));

            modal.Finish(result.Message, result.Succeeded
                ? OperationStepState.Done
                : result.Failed.Count == paths.Length ? OperationStepState.Error : OperationStepState.Warning);

            if (result.Succeeded)
            {
                ClearSelection();
                Note(result.Message);
            }
            else
            {
                // Keep the failures ticked so the user can retry just those.
                _selected.Clear();
                foreach (var path in result.Failed.Keys) _selected.Add(path);
                SelectedCount = _selected.Count;
                Fail(result.Message);
            }
        }
        catch (Exception ex)
        {
            modal.Finish($"Couldn't finish: {ex.Message}", OperationStepState.Error);
            Fail(ex.Message);
        }
        finally
        {
            IsBusy = false;
            // Installing platform-tools changes whether adb exists, which Home reports on.
            await RefreshAsync();
            _services.NotifyStateChanged();
        }
    }

    /// <summary>Jump to Home — offered when the CLI isn't installed.</summary>
    [RelayCommand]
    private void GoHome() => _nav.GoHome();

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
