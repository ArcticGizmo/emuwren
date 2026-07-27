namespace Emuwren.Core.Cli;

/// <summary>
/// The result of one Android CLI invocation, with the tool's habitual noise already stripped.
///
/// There is deliberately no <c>Success</c> property. The CLI's exit code does not mean what an exit code
/// normally means — a wholly successful <c>android sdk list</c> exits <c>9</c>, and under output
/// redirection it has been seen to exit <c>0xC0000409</c>. So each caller decides whether a run worked by
/// looking at what it printed, which is the only signal that has proved trustworthy. See
/// docs/implementation-plan.md §1.2.
/// </summary>
/// <param name="Lines">stdout, split into non-empty lines, noise removed.</param>
/// <param name="Problems">stderr lines that were <i>not</i> recognised noise — a real diagnostic.</param>
/// <param name="ExitCode">Recorded for display and bug reports only. Never branch on it.</param>
public sealed record CliOutput(IReadOnlyList<string> Lines, IReadOnlyList<string> Problems, int ExitCode)
{
    /// <summary>The CLI printed something to stderr that wasn't its usual analytics grumbling.</summary>
    public bool HasProblems => Problems.Count > 0;

    /// <summary>The unrecognised stderr, joined — suitable for showing the user verbatim.</summary>
    public string ProblemText => string.Join(Environment.NewLine, Problems);

    /// <summary>stdout rejoined, for the callers that want the whole blob.</summary>
    public string Text => string.Join(Environment.NewLine, Lines);
}
