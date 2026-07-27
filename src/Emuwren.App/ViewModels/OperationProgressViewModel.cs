using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Emuwren.Core.Operations;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>
/// Drives the non-blocking operation-progress window: a heading plus a live checklist of
/// <see cref="OperationStepViewModel"/> rows. The owning page seeds it from a plan
/// (<see cref="Load"/>), feeds it per-step reports off the background thread via <see cref="Apply"/>
/// (safe: the report is marshalled to the UI thread by <c>Progress&lt;T&gt;</c>), and calls
/// <see cref="Finish"/> when the operation has gone as far as it can — which enables the Close button.
/// </summary>
public partial class OperationProgressViewModel(string heading) : ViewModelBase
{
    public string Heading { get; } = heading;

    public ObservableCollection<OperationStepViewModel> Steps { get; } = [];

    /// <summary>Enables the Close button — the operation has finished (success, warning, or error).</summary>
    [ObservableProperty] private bool _canClose;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    private string? _summary;

    /// <summary>Colour of the final summary line: green / yellow / red for the overall outcome.</summary>
    [ObservableProperty] private IBrush _summaryBrush = Brush("MutedBrush");

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    /// <summary>Populate the checklist from a service-computed plan (every row starts Pending).</summary>
    public void Load(IEnumerable<OperationStep> plan)
    {
        foreach (var step in plan)
            Steps.Add(new OperationStepViewModel(step.Id, step.Label, step.SubStep));
    }

    /// <summary>Append an extra row the page drives itself, returning it so the caller can transition it.</summary>
    public OperationStepViewModel AddStep(string id, string label, bool subStep = false)
    {
        var vm = new OperationStepViewModel(id, label, subStep);
        Steps.Add(vm);
        return vm;
    }

    /// <summary>Apply one progress report to its row (the <see cref="System.IProgress{T}"/> sink). A report
    /// carrying <see cref="OperationStepProgress.Output"/> is a streamed line — append it; otherwise it's
    /// a state transition.</summary>
    public void Apply(OperationStepProgress report)
    {
        if (Steps.FirstOrDefault(s => s.Id == report.StepId) is not { } step) return;

        if (report.Output is { } line)
        {
            step.AppendOutput(line);
            return;
        }

        step.State = report.State;
        if (report.Detail is { Length: > 0 }) step.Detail = report.Detail;
    }

    /// <summary>Mark the operation complete: any row still Running is settled, the summary is shown, and
    /// Close becomes available. Rows never reached stay hollow.</summary>
    public void Finish(string summary, OperationStepState outcome)
    {
        foreach (var step in Steps)
        {
            if (step.State == OperationStepState.Running)
                step.State = outcome == OperationStepState.Error ? OperationStepState.Error : OperationStepState.Done;
        }
        Summary = summary;
        SummaryBrush = outcome switch
        {
            OperationStepState.Warning => Brush("WarnBrush"),
            OperationStepState.Error => Brush("DangerBrush"),
            _ => Brush("OkBrush"),
        };
        CanClose = true;
    }
}
