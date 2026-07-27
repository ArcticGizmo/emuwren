using System.Text;

namespace Emuwren.Core.Processes;

/// <summary>The captured outcome of running an external process.</summary>
public sealed record ProcessResult(
    string Executable,
    IReadOnlyList<string> Arguments,
    int ExitCode,
    string StdOut,
    string StdErr)
{
    /// <summary>
    /// Exited zero. Deliberately <b>not</b> used for the Android CLI: it returns non-zero on
    /// successful runs (see <c>AndroidCliRunner</c> and docs/implementation-plan.md §1.2). Only
    /// trust this for tools that honour their own exit codes, like winget.
    /// </summary>
    public bool Success => ExitCode == 0;

    /// <summary>Throw a legible <see cref="ProcessException"/> if the process exited non-zero.</summary>
    public ProcessResult EnsureSuccess()
    {
        if (Success) return this;
        throw new ProcessException(this);
    }

    /// <summary>stdout split into non-empty, trimmed-of-CR lines.</summary>
    public IReadOnlyList<string> OutLines => Split(StdOut);

    /// <summary>stderr split into non-empty, trimmed-of-CR lines.</summary>
    public IReadOnlyList<string> ErrLines => Split(StdErr);

    // CRs are stripped *before* empties are dropped: on Windows a blank line arrives as "\r", which
    // RemoveEmptyEntries doesn't consider empty, so trimming afterwards would leave a phantom "" row.
    static string[] Split(string text)
        => text.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0)
            .ToArray();

    internal string CommandLine => $"{Executable} {string.Join(' ', Arguments)}";
}

/// <summary>Thrown when a process exits non-zero and the caller asked for success.</summary>
public sealed class ProcessException(ProcessResult result) : Exception(Build(result))
{
    public ProcessResult Result { get; } = result;

    static string Build(ProcessResult r)
    {
        var sb = new StringBuilder();
        sb.Append($"command failed (exit {r.ExitCode}): {r.CommandLine}");
        if (!string.IsNullOrWhiteSpace(r.StdErr))
            sb.Append($"\n{r.StdErr.TrimEnd()}");
        return sb.ToString();
    }
}
