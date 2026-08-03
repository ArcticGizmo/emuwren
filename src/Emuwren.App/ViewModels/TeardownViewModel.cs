using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Operations;
using Emuwren.Core.Teardown;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>One teardown action as a tickable row, with what it would actually destroy.</summary>
public sealed partial class TeardownItemViewModel(TeardownItem item) : ViewModelBase
{
    public TeardownItem Item { get; } = item;

    public TeardownAction Action => Item.Action;
    public string Title => Item.Title;
    public string Detail => Item.Detail;

    /// <summary>Only an available action can be ticked; the rest are shown so the state is legible.</summary>
    public bool CanSelect => Item.Available;

    [ObservableProperty] private bool _isSelected;

    /// <summary>Destroys something re-running setup can't bring back — emulator disk images.</summary>
    public bool Irreversible => Item.Irreversible;

    /// <summary>Shown on a row that can't run: why not, or that it's already done.</summary>
    public string? Blocker => Item.Blocker;

    public bool HasBlocker => Blocker is { Length: > 0 };

    /// <summary>Available rows read at full strength; already-done and blocked ones are dimmed.</summary>
    public IBrush TitleBrush => Item.Available
        ? Brush(Irreversible ? "DangerBrush" : "FgBrush")
        : Brush("MutedBrush");
}

/// <summary>
/// The Teardown page: reverses setup, so setting things up can be tested more than once.
///
/// <para>
/// <b>Nothing here runs without a deliberate click and the typed confirmation phrase</b>, and nothing here
/// may be driven from a test, a script, or the headless renderer — see the teardown section of CLAUDE.md.
/// The only method safe to call from anywhere is <see cref="RefreshAsync"/>, which is read-only.
/// </para>
/// </summary>
public partial class TeardownViewModel : PageViewModel, IOperationHost
{
    readonly AppServices _services;
    readonly Navigator _nav;

    public override string Title => "Teardown";

    public event Action<OperationProgressViewModel>? OperationStarted;

    public ObservableCollection<TeardownItemViewModel> Items { get; } = [];

    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private bool _isBusy;

    /// <summary>What the user has to type. Bound so the view can name it rather than hardcoding it.</summary>
    public string ConfirmationPhrase => TeardownService.ConfirmationPhrase;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun), nameof(IsConfirmed))]
    private string _confirmation = "";

    public bool IsConfirmed => Confirmation.Trim() == ConfirmationPhrase;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun), nameof(HasSelection), nameof(RunLabel),
        nameof(SelectedIncludesIrreversible))]
    private int _selectedCount;

    public bool HasSelection => SelectedCount > 0;

    /// <summary>
    /// Both gates: something ticked <i>and</i> the phrase typed. A single misclick can't destroy anything.
    /// </summary>
    public bool CanRun => HasSelection && IsConfirmed && !IsBusy;

    public string RunLabel => SelectedCount switch
    {
        0 => "Run teardown",
        1 => "Run 1 teardown action",
        _ => $"Run {SelectedCount} teardown actions",
    };

    /// <summary>A ticked action destroys unrecoverable data — the view escalates its warning.</summary>
    public bool SelectedIncludesIrreversible =>
        Items.Any(i => i.IsSelected && i.Irreversible);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private bool _messageIsError;

    public bool HasMessage => Message.Length > 0;

    [ObservableProperty] private string _summary = "";

    /// <summary>The outcome of the last run, one line per action — including what couldn't be undone.</summary>
    public ObservableCollection<string> Results { get; } = [];

    public TeardownViewModel(AppServices services, Navigator nav)
    {
        _services = services;
        _nav = nav;
    }

    protected override void OnActivated() => _ = RefreshAsync();

    /// <summary>Re-inspect the machine. Read-only, and the only method here that's safe to call freely.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            var items = await AppServices.RunAsync(() => _services.Teardown.Inspect());

            foreach (var existing in Items) existing.PropertyChanged -= OnItemChanged;
            Items.Clear();

            foreach (var item in items)
            {
                var row = new TeardownItemViewModel(item);
                row.PropertyChanged += OnItemChanged;
                Items.Add(row);
            }

            SelectedCount = 0;
            var available = items.Count(i => i.Available);
            Summary = available == 0
                ? "There's nothing set up to tear down."
                : $"{available} of {items.Count} actions have something to undo.";
        }
        catch (Exception ex)
        {
            Fail($"Couldn't work out what's set up: {ex.Message}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TeardownItemViewModel.IsSelected)) return;
        SelectedCount = Items.Count(i => i.IsSelected);
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in Items) item.IsSelected = false;
        Confirmation = "";
    }

    /// <summary>
    /// Run the ticked actions. Reachable only with both gates satisfied; the service checks the phrase again
    /// itself, so a mis-wired command can't get through.
    /// </summary>
    [RelayCommand]
    private async Task RunAsync()
    {
        if (!CanRun) return;

        var actions = Items.Where(i => i.IsSelected).Select(i => i.Action).ToArray();
        var phrase = Confirmation.Trim();

        var modal = new OperationProgressViewModel("Tearing down");
        modal.Load(_services.Teardown.Plan(actions));
        OperationStarted?.Invoke(modal);

        IsBusy = true;
        Results.Clear();
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var outcomes = await AppServices.RunAsync(() =>
                _services.Teardown.Execute(actions, phrase, progress));

            foreach (var outcome in outcomes)
                Results.Add((outcome.Succeeded ? "✓ " : "! ") + outcome.Message);

            var failed = outcomes.Count(o => !o.Succeeded);
            if (failed == 0)
            {
                modal.Finish($"Tore down {outcomes.Count} thing{(outcomes.Count == 1 ? "" : "s")}.",
                    OperationStepState.Done);
                Note("Done. Home will show what's left.");
            }
            else
            {
                // Partial teardown matters more than partial setup: a half-cleared state is exactly what
                // makes the next setup test lie to you.
                modal.Finish($"{failed} of {outcomes.Count} didn't fully complete — see the details.",
                    OperationStepState.Warning);
                Fail($"{failed} action{(failed == 1 ? "" : "s")} couldn't finish. Check the results below before testing setup again.");
            }
        }
        catch (Exception ex)
        {
            modal.Finish($"Teardown failed: {ex.Message}", OperationStepState.Error);
            Fail(ex.Message);
        }
        finally
        {
            IsBusy = false;
            Confirmation = "";
            await RefreshAsync();
            _services.NotifyStateChanged();
        }
    }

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
