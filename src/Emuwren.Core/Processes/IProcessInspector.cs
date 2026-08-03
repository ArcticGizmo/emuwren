using System.Diagnostics;

namespace Emuwren.Core.Processes;

/// <summary>A process that's running right now.</summary>
/// <param name="Id">PID, so the user can find it in Task Manager.</param>
/// <param name="Name">Process name without the extension, e.g. <c>adb</c>.</param>
/// <param name="ExecutablePath">Full path to its image, or null when it couldn't be read — that happens for
/// processes owned by another user or running elevated, and is not an error.</param>
public sealed record RunningProcess(int Id, string Name, string? ExecutablePath)
{
    /// <summary>"adb (48512)" — enough for the user to identify and close it.</summary>
    public string Describe => $"{Name} ({Id})";
}

/// <summary>
/// Reads the process list. An interface so the "is anything using this?" checks can be tested without
/// starting real processes.
/// </summary>
public interface IProcessInspector
{
    /// <summary>Running processes with this name (no extension, case-insensitive).</summary>
    IReadOnlyList<RunningProcess> ByName(string name);

    /// <summary>
    /// Running processes whose executable lives under any of <paramref name="roots"/> — i.e. things that
    /// would hold a lock on files about to be deleted.
    /// </summary>
    /// <remarks>
    /// Best-effort by design. It finds a process by where its <i>image</i> lives, which catches the cases
    /// that actually bite (adb and the emulator running out of the SDK), but it cannot see a process holding
    /// SDK files from elsewhere — Android Studio, say. That gap is what <see cref="HoldersOfFiles"/> closes:
    /// this stays the cheap, fake-friendly way to pick <i>our own</i> processes to stop, and the reverse
    /// lookup is the precise way to diagnose who's actually locking a given file.
    /// </remarks>
    IReadOnlyList<RunningProcess> UnderAnyOf(IEnumerable<string> roots);

    /// <summary>
    /// The reverse of <see cref="UnderAnyOf"/>: given specific files, the processes that currently hold a
    /// handle to any of them. This is the true answer to "what's locking this?" — it sees <i>every</i>
    /// holder, whatever its executable is or wherever it lives (Android Studio, an emulator from another SDK,
    /// an antivirus scanner mid-scan), which the image-location heuristic cannot.
    /// </summary>
    /// <remarks>
    /// Backed by the Windows Restart Manager on the real implementation, and empty off Windows. System and
    /// critical processes are excluded — they must never appear in a list that offers to end them.
    /// </remarks>
    IReadOnlyList<RunningProcess> HoldersOfFiles(IEnumerable<string> filePaths);

    /// <summary>Ask a process to end, forcibly. Returns false if it couldn't be killed or had already gone.</summary>
    bool Terminate(int id);
}

/// <summary>Real <see cref="IProcessInspector"/> over <see cref="Process"/>.</summary>
public sealed class ProcessInspector : IProcessInspector
{
    public IReadOnlyList<RunningProcess> ByName(string name)
    {
        try
        {
            return Process.GetProcessesByName(name).Select(Describe).ToArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            return [];
        }
    }

    public IReadOnlyList<RunningProcess> UnderAnyOf(IEnumerable<string> roots)
    {
        var normalised = roots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
            .ToArray();
        if (normalised.Length == 0) return [];

        var holders = new List<RunningProcess>();
        Process[] all;
        try { all = Process.GetProcesses(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { return []; }

        foreach (var process in all)
        {
            try
            {
                var described = Describe(process);
                if (described.ExecutablePath is not { Length: > 0 } path) continue;

                var full = Path.GetFullPath(path);
                if (normalised.Any(root => full.StartsWith(root + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)))
                    holders.Add(described);
            }
            catch
            {
                // A process that vanished mid-enumeration, or one we can't read. Neither is our problem.
            }
            finally
            {
                process.Dispose();
            }
        }

        return holders;
    }

    public IReadOnlyList<RunningProcess> HoldersOfFiles(IEnumerable<string> filePaths)
    {
        var files = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0 || !OperatingSystem.IsWindows()) return [];

        try { return RestartManager.WhoIsLocking(files); }
        catch
        {
            // The Restart Manager is best-effort: if a session can't be opened we'd rather report no reverse
            // lookup than crash a read-only inspection. The image-location holder check still stands.
            return [];
        }
    }

    public bool Terminate(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5_000);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            // Already gone, which is the outcome we wanted.
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    static RunningProcess Describe(Process process)
    {
        string? path = null;
        // MainModule throws for processes owned by another user or running elevated. That's expected on a
        // normal desktop, so it's a missing path rather than a failure.
        try { path = process.MainModule?.FileName; }
        catch { }

        return new RunningProcess(process.Id, process.ProcessName, path);
    }
}
