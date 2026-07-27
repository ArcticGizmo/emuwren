using Emuwren.Core.Processes;

namespace Emuwren.Tests;

/// <summary>
/// An <see cref="IProcessRunner"/> that records every invocation and replays canned results, so a
/// service's <b>command shapes</b> can be asserted without anything being executed.
/// </summary>
public sealed class RecordingProcessRunner : IProcessRunner
{
    readonly List<Func<string, IReadOnlyList<string>, ProcessResult?>> _responders = [];

    /// <summary>Every call made, in order.</summary>
    public List<Invocation> Calls { get; } = [];

    /// <summary>The default result for a call no responder claims.</summary>
    public ProcessResult Default { get; set; } = new("", [], 0, "", "");

    /// <summary>Reply with <paramref name="stdout"/> when the arguments contain all of <paramref name="argsContain"/>.</summary>
    public RecordingProcessRunner Returns(string stdout, params string[] argsContain)
        => Responds((_, args) => argsContain.All(args.Contains)
            ? new ProcessResult("", args, 0, stdout, "")
            : null);

    /// <summary>Reply with a full canned result when <paramref name="responder"/> claims the call.</summary>
    public RecordingProcessRunner Responds(Func<string, IReadOnlyList<string>, ProcessResult?> responder)
    {
        _responders.Add(responder);
        return this;
    }

    public ProcessResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default,
        Action<string>? onOutput = null)
    {
        Calls.Add(new Invocation(executable, [.. arguments], workingDirectory));

        foreach (var responder in _responders)
        {
            if (responder(executable, arguments) is not { } canned) continue;
            var result = canned with { Executable = executable, Arguments = arguments };
            // Replay the captured stdout through the streaming sink, so callers that only read the
            // stream (rather than the returned text) behave the same as against a real process.
            if (onOutput is not null)
                foreach (var line in result.OutLines)
                    onOutput(line);
            return result;
        }

        return Default with { Executable = executable, Arguments = arguments };
    }

    /// <summary>One recorded call.</summary>
    public sealed record Invocation(string Executable, IReadOnlyList<string> Arguments, string? WorkingDirectory)
    {
        /// <summary>The arguments joined with spaces, for readable assertions.</summary>
        public string ArgLine => string.Join(' ', Arguments);
    }
}
