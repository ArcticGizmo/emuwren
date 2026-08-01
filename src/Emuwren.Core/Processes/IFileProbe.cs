namespace Emuwren.Core.Processes;

/// <summary>
/// The narrow slice of filesystem the locators need. An interface purely so discovery can be
/// unit-tested against a made-up directory tree, without creating files.
/// </summary>
public interface IFileProbe
{
    bool FileExists(string path);
    bool DirectoryExists(string path);

    /// <summary>
    /// Immediate child directories of <paramref name="parent"/> matching <paramref name="pattern"/>.
    /// Returns empty (never throws) when the parent doesn't exist or can't be read.
    /// </summary>
    IReadOnlyList<string> Directories(string parent, string pattern);

    /// <summary>
    /// The whole contents of a small text file, or null if it's missing or can't be read. For reading
    /// a JDK's <c>release</c> file to learn its version without spawning the JVM — never throws, so a
    /// locked or absent file just reads as "don't know".
    /// </summary>
    string? ReadFileText(string path);
}

/// <summary>Real filesystem implementation of <see cref="IFileProbe"/>.</summary>
public sealed class FileProbe : IFileProbe
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> Directories(string parent, string pattern)
    {
        try { return Directory.GetDirectories(parent, pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public string? ReadFileText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
