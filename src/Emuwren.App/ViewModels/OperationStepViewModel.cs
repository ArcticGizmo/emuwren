using System;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Emuwren.Core.Operations;
using static Emuwren.App.Theme;

namespace Emuwren.App.ViewModels;

/// <summary>One row in the operation-progress checklist: a label plus a status indicator that
/// transitions Pending → Running (blue spinner) → Done/Warning/Error. Colours and glyph derive from
/// <see cref="State"/> so the view binds a single enum.</summary>
public partial class OperationStepViewModel : ViewModelBase
{
    /// <summary>Live-output view keeps only the last few lines — the tail is where the action is, and a
    /// bounded line count means the newest output is always on screen without scrolling. Twelve rather
    /// than a handful because winget prints the package's licence and agreement block through here, and
    /// six lines of it reads as a fragment.</summary>
    const int MaxOutputLines = 12;

    public OperationStepViewModel(string id, string label, bool subStep = false)
    {
        Id = id;
        _label = label;
        SubStep = subStep;
    }

    public string Id { get; }

    /// <summary>A child row (one package, one command) the view indents under its parent.</summary>
    public bool SubStep { get; }

    /// <summary>Left indent for the row — sub-steps sit under their parent.</summary>
    public Thickness RowMargin => SubStep ? new Thickness(26, 2, 0, 2) : new Thickness(0, 4, 0, 2);

    /// <summary>Sub-step labels are usually a package path or a command, so render them monospace.</summary>
    public FontFamily LabelFont => SubStep ? FontFamily.Parse("Cascadia Code, Consolas, monospace") : FontFamily.Default;
    public double LabelSize => SubStep ? 12 : 13;

    [ObservableProperty] private string _label;

    /// <summary>Short note shown after the label for the Warning/Error states (e.g. the failing command).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    private string? _detail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(ShowStaticIndicator),
        nameof(IndicatorBrush), nameof(Glyph), nameof(LabelBrush), nameof(ShowOutput))]
    private OperationStepState _state = OperationStepState.Pending;

    /// <summary>Rolling tail of the command's output, shown live while it runs (and kept visible
    /// afterwards if it warned/errored, so the failure is readable).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutput), nameof(ShowOutput))]
    private string? _liveOutput;

    public bool HasOutput => !string.IsNullOrEmpty(LiveOutput);

    /// <summary>Show the output box while running, or afterwards if the step didn't cleanly succeed.</summary>
    public bool ShowOutput => HasOutput && State is OperationStepState.Running
        or OperationStepState.Warning or OperationStepState.Error;

    /// <summary>
    /// Append one streamed line, keeping only the last <see cref="MaxOutputLines"/>.
    /// </summary>
    /// <remarks>
    /// The runner splits on <c>\n</c> only, but winget repaints its download progress with bare carriage
    /// returns — so a whole progress animation arrives as one line holding every frame it ever drew. Only
    /// the last frame is worth showing; without this the box either stays empty for the length of the
    /// download and then shows one unreadably long line, or (once wrapped) balloons to fill the window.
    /// </remarks>
    public void AppendOutput(string line)
    {
        var latest = LastFrame(line);
        if (latest.Length == 0) return;

        var lines = (LiveOutput ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Append(latest);
        LiveOutput = string.Join('\n', lines.TakeLast(MaxOutputLines));
    }

    /// <summary>The text after the last carriage return — what the line would actually read on a console.</summary>
    static string LastFrame(string line)
    {
        var frame = line.LastIndexOf('\r') is var at && at >= 0 ? line[(at + 1)..] : line;
        return frame.TrimEnd();
    }

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    /// <summary>True while this step runs — the view shows the spinning ring instead of the static circle.</summary>
    public bool IsRunning => State == OperationStepState.Running;

    /// <summary>The static circle is shown for every non-running state.</summary>
    public bool ShowStaticIndicator => State != OperationStepState.Running;

    /// <summary>Circle colour: muted outline until done, then green/yellow/red per outcome.</summary>
    public IBrush IndicatorBrush => State switch
    {
        OperationStepState.Done => Brush("OkBrush"),
        OperationStepState.Warning => Brush("WarnBrush"),
        OperationStepState.Error => Brush("DangerBrush"),
        _ => Brush("MutedBrush"),
    };

    /// <summary>Centre glyph for the terminal states (empty for pending — a hollow circle).</summary>
    public string Glyph => State switch
    {
        OperationStepState.Done => "✓",
        OperationStepState.Warning => "!",
        OperationStepState.Error => "✕",
        _ => "",
    };

    /// <summary>Pending rows are dimmed; once a step has run (or is running) it reads at full strength.</summary>
    public IBrush LabelBrush => State == OperationStepState.Pending ? Brush("MutedBrush") : Brush("FgBrush");
}
