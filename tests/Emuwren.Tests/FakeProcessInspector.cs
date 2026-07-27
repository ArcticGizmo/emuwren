using Emuwren.Core.Processes;

namespace Emuwren.Tests;

/// <summary>
/// An in-memory process list. Essential rather than convenient: the real inspector reads the developer's
/// actual processes and can terminate them, so no test may go near it.
/// </summary>
public sealed class FakeProcessInspector : IProcessInspector
{
    readonly List<RunningProcess> _running = [];

    /// <summary>PIDs <see cref="Terminate"/> was asked to kill, in order.</summary>
    public List<int> Terminated { get; } = [];

    /// <summary>When true, <see cref="Terminate"/> reports failure and leaves the process running.</summary>
    public bool TerminateFails { get; set; }

    /// <summary>Add a running process.</summary>
    public FakeProcessInspector With(int id, string name, string? executablePath = null)
    {
        _running.Add(new RunningProcess(id, name, executablePath));
        return this;
    }

    /// <summary>Remove a process, to model something exiting between two checks.</summary>
    public FakeProcessInspector Without(int id)
    {
        _running.RemoveAll(p => p.Id == id);
        return this;
    }

    public IReadOnlyList<RunningProcess> ByName(string name)
        => _running.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();

    public IReadOnlyList<RunningProcess> UnderAnyOf(IEnumerable<string> roots)
    {
        var normalised = roots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
            .ToArray();

        return _running
            .Where(p => p.ExecutablePath is { Length: > 0 })
            .Where(p => normalised.Any(root => Path.GetFullPath(p.ExecutablePath!)
                .StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    public bool Terminate(int id)
    {
        Terminated.Add(id);
        if (TerminateFails) return false;

        _running.RemoveAll(p => p.Id == id);
        return true;
    }
}
