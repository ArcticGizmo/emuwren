using Emuwren.Core.Processes;

namespace Emuwren.Core.Cli;

/// <summary>
/// Everything <see cref="AndroidCliLocator"/> searches, as plain data — so discovery is a pure
/// function of its inputs and can be tested without touching the real environment.
/// </summary>
/// <param name="Override">An explicit executable path that wins over every other candidate.</param>
/// <param name="PathDirectories">Directories to search, in precedence order.</param>
/// <param name="LocalAppData">Windows <c>%LOCALAPPDATA%</c>.</param>
/// <param name="UserProfile">Windows <c>%USERPROFILE%</c>.</param>
public sealed record CliSearchContext(
    string? Override,
    IReadOnlyList<string> PathDirectories,
    string LocalAppData,
    string UserProfile)
{
    /// <summary>
    /// Build a context from this process's environment. <paramref name="extraPathDirectories"/> is
    /// searched <b>before</b> the process <c>PATH</c> — the App passes the freshly-read user <c>PATH</c>
    /// there, because a just-completed install has updated the registry but not this already-running
    /// process's copy of the environment.
    /// </summary>
    public static CliSearchContext FromEnvironment(IReadOnlyList<string>? extraPathDirectories = null)
    {
        var dirs = new List<string>();
        if (extraPathDirectories is not null) dirs.AddRange(extraPathDirectories);
        dirs.AddRange(SplitPath(Environment.GetEnvironmentVariable("PATH")));

        return new CliSearchContext(
            Environment.GetEnvironmentVariable(AndroidCliLocator.OverrideEnvVar),
            dirs,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    /// <summary>Split a <c>PATH</c>-style value into directories, dropping blanks and stray quotes.</summary>
    public static IReadOnlyList<string> SplitPath(string? path)
        => (path ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('"'))
            .Where(d => d.Length > 0)
            .ToArray();
}

/// <summary>
/// Finds the Android CLI executable. Ordered so the copy a terminal would run wins, because a user
/// debugging their setup expects Emuwren and their shell to agree about which <c>android</c> is in play:
///
/// <list type="number">
/// <item><c>EMUWREN_ANDROID_CLI</c>, if it points at a real file — the escape hatch.</item>
/// <item>The <c>PATH</c>, in order.</item>
/// <item>winget's package directory, globbed — the trailing segment of
///   <c>Google.AndroidCLI_&lt;source&gt;_&lt;hash&gt;</c> is winget's, not ours, so it is never hardcoded.</item>
/// <item>winget's shim directory.</item>
/// <item>The per-user directories Google's <c>install.cmd</c> may use.</item>
/// </list>
///
/// The last two exist for the window straight after an install, when the executable is on disk and on
/// the stored <c>PATH</c> but not yet visible to running processes.
/// </summary>
public sealed class AndroidCliLocator(IFileProbe probe)
{
    /// <summary>Points Emuwren at a specific <c>android</c> executable, overriding discovery.</summary>
    public const string OverrideEnvVar = "EMUWREN_ANDROID_CLI";

    /// <summary>The executable's file name on Windows (the only platform Emuwren targets).</summary>
    public const string ExecutableName = "android.exe";

    /// <summary>winget's id for the CLI — used both to glob its package folder and to install it.</summary>
    public const string WingetPackageId = "Google.AndroidCLI";

    public AndroidCliLocation Locate(CliSearchContext context)
    {
        if (context.Override is { Length: > 0 } explicitPath && probe.FileExists(explicitPath))
            return new AndroidCliLocation(explicitPath, CliDiscovery.EnvOverride);

        foreach (var dir in context.PathDirectories)
        {
            var candidate = Path.Combine(dir, ExecutableName);
            if (probe.FileExists(candidate))
                return new AndroidCliLocation(candidate, CliDiscovery.Path);
        }

        // winget installs this package as a "portable", i.e. a bare exe in a per-package folder whose
        // name ends in a source+publisher hash. Glob rather than guess the hash.
        var packagesRoot = Path.Combine(context.LocalAppData, "Microsoft", "WinGet", "Packages");
        foreach (var dir in probe.Directories(packagesRoot, WingetPackageId + "_*"))
        {
            var candidate = Path.Combine(dir, ExecutableName);
            if (probe.FileExists(candidate))
                return new AndroidCliLocation(candidate, CliDiscovery.WingetPackage);
        }

        var shim = Path.Combine(context.LocalAppData, "Microsoft", "WinGet", "Links", ExecutableName);
        if (probe.FileExists(shim))
            return new AndroidCliLocation(shim, CliDiscovery.WingetPackage);

        foreach (var candidate in LocalInstallCandidates(context))
        {
            if (probe.FileExists(candidate))
                return new AndroidCliLocation(candidate, CliDiscovery.LocalInstall);
        }

        return AndroidCliLocation.Missing;
    }

    /// <summary>
    /// Where a local (non-winget) install might have put the executable. Google documents the
    /// <c>install.cmd</c> one-liner but not its target directory, so this is a best-effort sweep of the
    /// conventional per-user locations rather than a known answer. It only matters for the moments
    /// before the installer's <c>PATH</c> change is visible — after that, rule 2 finds it.
    /// </summary>
    static IEnumerable<string> LocalInstallCandidates(CliSearchContext c)
    {
        yield return Path.Combine(c.LocalAppData, "Android", "cli", ExecutableName);
        yield return Path.Combine(c.LocalAppData, "Programs", "android-cli", ExecutableName);
        yield return Path.Combine(c.LocalAppData, "Google", "AndroidCLI", ExecutableName);
        yield return Path.Combine(c.UserProfile, ".android", "cli", ExecutableName);
        yield return Path.Combine(c.UserProfile, ".android-cli", "bin", ExecutableName);
        yield return Path.Combine(c.UserProfile, ".local", "bin", ExecutableName);
    }
}
