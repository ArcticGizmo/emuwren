namespace Emuwren.Core.Operations;

/// <summary>How far one step of a long-running operation has got.</summary>
public enum OperationStepState
{
    /// <summary>Not started (or never reached, if the operation failed earlier).</summary>
    Pending,
    Running,
    Done,
    /// <summary>Finished, but not cleanly — the operation carried on regardless.</summary>
    Warning,
    /// <summary>Failed, stopping the operation.</summary>
    Error,
}

/// <summary>
/// One planned row in an operation's checklist. Services publish a plan up front (so the user sees the
/// whole shape of what's about to happen) and then report transitions against it by <see cref="Id"/>.
/// </summary>
/// <param name="Id">Stable key the progress reports are matched on.</param>
/// <param name="Label">What the user reads.</param>
public sealed record OperationStep(string Id, string Label)
{
    /// <summary>A child row the view indents under its parent — e.g. one package inside "Install packages".</summary>
    public bool SubStep { get; init; }
}

/// <summary>
/// A single report against a step: either a state transition (with an optional short detail) or one
/// streamed output line. Delivered through <see cref="IProgress{T}"/>, so the UI thread marshalling is
/// somebody else's problem.
/// </summary>
/// <param name="StepId">Which <see cref="OperationStep.Id"/> this is about.</param>
/// <param name="State">The step's state — ignored when <see cref="Output"/> is set.</param>
public sealed record OperationStepProgress(string StepId, OperationStepState State)
{
    /// <summary>Short note shown after the label, e.g. the failing command or a package count.</summary>
    public string? Detail { get; init; }

    /// <summary>One line of live output. When set, this report appends rather than transitioning.</summary>
    public string? Output { get; init; }
}
