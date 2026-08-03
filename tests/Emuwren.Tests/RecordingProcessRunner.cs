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
        Action<string>? onOutput = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        Calls.Add(new Invocation(executable, [.. arguments], workingDirectory, environment));

        foreach (var responder in _responders)
        {
            if (responder(executable, arguments) is { } canned)
                return Replay(canned with { Executable = executable, Arguments = arguments }, onOutput);
        }

        return Replay(Default with { Executable = executable, Arguments = arguments }, onOutput);
    }

    /// <summary>
    /// Push the canned output through the streaming sink before returning it, so a caller that only
    /// reads the stream (a progress checklist) behaves the same here as against a real process. Applies
    /// to the default result too — otherwise streaming looks broken purely because no responder matched.
    /// </summary>
    static ProcessResult Replay(ProcessResult result, Action<string>? onOutput)
    {
        if (onOutput is null) return result;

        // Real processes interleave the two streams in arrival order; ordering between them isn't
        // reproducible, so stdout then stderr is as faithful as a fake can be.
        foreach (var line in result.OutLines) onOutput(line);
        foreach (var line in result.ErrLines) onOutput(line);
        return result;
    }

    /// <summary>One recorded call.</summary>
    public sealed record Invocation(
        string Executable,
        IReadOnlyList<string> Arguments,
        string? WorkingDirectory,
        IReadOnlyDictionary<string, string>? Environment = null)
    {
        /// <summary>The arguments joined with spaces, for readable assertions.</summary>
        public string ArgLine => string.Join(' ', Arguments);

        /// <summary>An environment variable this call was given, or null.</summary>
        public string? Env(string name)
            => Environment is not null && Environment.TryGetValue(name, out var value) ? value : null;
    }
}
