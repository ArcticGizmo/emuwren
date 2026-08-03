using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;
using Emuwren.Core.Teardown;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>
/// One process holding a handle to an AVD's files, as a row with a Kill button. Found by the reverse lookup,
/// so it names the real culprit — the emulator, but equally Android Studio or an antivirus — that a delete
/// would otherwise fail on with an unhelpful "access denied".
/// </summary>
public sealed partial class TeardownHolderViewModel(RunningProcess process, Func<int, Task> kill) : ViewModelBase
{
    public int Id => process.Id;

    /// <summary>"qemu-system-x86_64 (31337)" — enough to recognise it in Task Manager.</summary>
    public string Describe => process.Describe;

    /// <summary>Where it's running from, when that could be read. Blank for elevated or other-user holders.</summary>
    public string? Path => process.ExecutablePath;

    public bool HasPath => Path is { Length: > 0 };

    [ObservableProperty] private bool _isKilling;

    [RelayCommand]
    private async Task KillAsync()
    {
        if (IsKilling) return;
        IsKilling = true;
        try { await kill(Id); }
        finally { IsKilling = false; }
    }
}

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

    /// <summary>
    /// Ticked and held on because another selected action requires it (a delete needs the adb server stopped
    /// first). The user can't untick it while the action that needs it is selected.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private bool _isLocked;

    /// <summary>The checkbox is interactive only when the action is available and not force-held on.</summary>
    public bool CanToggle => CanSelect && !IsLocked;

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

    /// <summary>The actions the user has ticked themselves — the source of truth, kept apart from the ones
    /// force-ticked as prerequisites so unticking a delete can revert its prerequisite.</summary>
    readonly HashSet<TeardownAction> _manual = [];

    /// <summary>Set while the dependency pass is writing back to the rows, so its own writes aren't mistaken
    /// for user clicks.</summary>
    bool _applyingDependencies;

    /// <summary>Processes holding an AVD's files open right now, each killable on its own — the reverse
    /// lookup's answer to "what's stopping my devices from deleting?".</summary>
    public ObservableCollection<TeardownHolderViewModel> Holders { get; } = [];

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
            var holders = await AppServices.RunAsync(() => _services.Teardown.AvdFileHolders());

            foreach (var existing in Items) existing.PropertyChanged -= OnItemChanged;
            Items.Clear();
            _manual.Clear();

            foreach (var item in items)
            {
                var row = new TeardownItemViewModel(item);
                row.PropertyChanged += OnItemChanged;
                Items.Add(row);
            }

            Holders.Clear();
            foreach (var holder in holders)
                Holders.Add(new TeardownHolderViewModel(holder, KillHolderAsync));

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

        // A write from the dependency pass isn't a user choice — just keep the count in step.
        if (_applyingDependencies)
        {
            SelectedCount = Items.Count(i => i.IsSelected);
            return;
        }

        // A real click: record the user's intent, then re-derive the forced prerequisites from it.
        if (sender is TeardownItemViewModel row)
        {
            if (row.IsSelected) _manual.Add(row.Action);
            else _manual.Remove(row.Action);
        }

        ApplyDependencies();
    }

    /// <summary>
    /// Tick and lock the prerequisites of whatever the user has selected (a delete needs the adb server
    /// stopped first), and release any that are no longer required — reverting a force-ticked prerequisite
    /// to whatever the user's own choice was. See <see cref="TeardownDependencies"/>.
    /// </summary>
    void ApplyDependencies()
    {
        var forced = TeardownDependencies.ForcedBy(_manual);

        _applyingDependencies = true;
        foreach (var item in Items)
        {
            // A prerequisite is only forced when it's actually available — there's nothing to lock on if,
            // say, the adb server isn't even running.
            var lockedOn = forced.Contains(item.Action) && item.CanSelect;
            item.IsLocked = lockedOn;
            item.IsSelected = item.CanSelect && (lockedOn || _manual.Contains(item.Action));
        }
        _applyingDependencies = false;

        SelectedCount = Items.Count(i => i.IsSelected);
    }

    /// <summary>
    /// End one holding process, then re-inspect so the list reflects reality — the kill is only believed once
    /// the process is gone. Driven solely by the user clicking Kill on a specific row.
    /// </summary>
    async Task KillHolderAsync(int id)
    {
        var describe = Holders.FirstOrDefault(h => h.Id == id)?.Describe ?? $"pid {id}";
        try
        {
            var gone = await AppServices.RunAsync(() => _services.Teardown.KillHolder(id));
            if (gone) Note($"Stopped {describe}.");
            else Fail($"Couldn't stop {describe}. It may be elevated — try closing it yourself.");
        }
        catch (Exception ex)
        {
            Fail($"Couldn't stop {describe}: {ex.Message}");
        }
        finally
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private void ClearSelection()
    {
        _manual.Clear();
        _applyingDependencies = true;
        foreach (var item in Items)
        {
            item.IsSelected = false;
            item.IsLocked = false;
        }
        _applyingDependencies = false;
        SelectedCount = 0;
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
