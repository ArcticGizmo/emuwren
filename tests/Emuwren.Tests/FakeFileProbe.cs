using Emuwren.Core.Processes;

namespace Emuwren.Tests;

/// <summary>
/// An in-memory <see cref="IFileProbe"/> over a made-up set of paths, so discovery logic can be tested
/// against any directory layout — including ones that would be awkward to create for real, like winget's
/// hashed package folders.
/// </summary>
public sealed class FakeFileProbe : IFileProbe
{
    readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _text = new(StringComparer.OrdinalIgnoreCase);

    public FakeFileProbe WithFile(params string[] paths)
    {
        foreach (var path in paths)
        {
            _files.Add(Normalise(path));
            // A file implies its ancestors, so DirectoryExists agrees with FileExists.
            for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                _dirs.Add(Normalise(dir));
        }
        return this;
    }

    /// <summary>A file that also has contents, so <see cref="ReadFileText"/> returns them — e.g. a JDK's
    /// <c>release</c> file.</summary>
    public FakeFileProbe WithFileText(string path, string contents)
    {
        WithFile(path);
        _text[Normalise(path)] = contents;
        return this;
    }

    public FakeFileProbe WithDirectory(params string[] paths)
    {
        foreach (var path in paths)
            for (var dir = path; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                _dirs.Add(Normalise(dir));
        return this;
    }

    /// <summary>
    /// Make a file disappear, so a test can model an uninstall or a delete taking effect part-way through
    /// an operation — which is how the verify-by-re-discovery paths get exercised.
    /// </summary>
    public FakeFileProbe Remove(params string[] paths)
    {
        foreach (var path in paths) _files.Remove(Normalise(path));
        return this;
    }

    public bool FileExists(string path) => _files.Contains(Normalise(path));

    public bool DirectoryExists(string path) => _dirs.Contains(Normalise(path));

    public string? ReadFileText(string path)
        => _text.TryGetValue(Normalise(path), out var contents) ? contents : null;

    public IReadOnlyList<string> Directories(string parent, string pattern)
    {
        var prefix = Normalise(parent) + Path.DirectorySeparatorChar;
        var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*") + "$";

        return _dirs
            .Where(d => d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(d => d[prefix.Length..])
            // Immediate children only.
            .Where(rest => rest.Length > 0 && !rest.Contains(Path.DirectorySeparatorChar))
            .Where(name => System.Text.RegularExpressions.Regex.IsMatch(
                name, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(name => Path.Combine(parent, name))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    static string Normalise(string path)
        => path.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
}
