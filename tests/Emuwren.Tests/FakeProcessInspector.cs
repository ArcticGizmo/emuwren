using Emuwren.Core.Processes;

namespace Emuwren.Tests;

/// <summary>
/// An in-memory process list. Essential rather than convenient: the real inspector reads the developer's
/// actual processes and can terminate them, so no test may go near it.
/// </summary>
public sealed class FakeProcessInspector : IProcessInspector
{
    readonly List<RunningProcess> _running = [];

    /// <summary>Configured file holders: each file path maps to the processes holding it.</summary>
    readonly Dictionary<string, List<RunningProcess>> _holders = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>Record that <paramref name="id"/> holds a handle to <paramref name="filePath"/> — the reverse
    /// lookup the real inspector gets from the Restart Manager.</summary>
    public FakeProcessInspector WithHolder(string filePath, int id, string name, string? executablePath = null)
    {
        var full = Path.GetFullPath(filePath);
        if (!_holders.TryGetValue(full, out var list)) _holders[full] = list = [];
        list.Add(new RunningProcess(id, name, executablePath));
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

    public IReadOnlyList<RunningProcess> HoldersOfFiles(IEnumerable<string> filePaths)
        => filePaths
            .Select(Path.GetFullPath)
            .SelectMany(p => _holders.TryGetValue(p, out var list) ? list : [])
            .GroupBy(p => p.Id)
            .Select(g => g.First())
            .ToArray();

    public bool Terminate(int id)
    {
        Terminated.Add(id);
        if (TerminateFails) return false;

        _running.RemoveAll(p => p.Id == id);
        // A terminated process no longer holds anything.
        foreach (var list in _holders.Values) list.RemoveAll(p => p.Id == id);
        return true;
    }
}
