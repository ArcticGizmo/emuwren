using Emuwren.Core.Cli;

namespace Emuwren.Core.Java;

/// <summary>
/// Everything <see cref="JavaService"/> looks at, as plain data — so JDK discovery is a pure function of
/// its inputs and can be tested against a made-up directory tree without touching the real machine, exactly
/// like <see cref="CliSearchContext"/>.
/// </summary>
/// <param name="PathDirectories">Directories to search for <c>java.exe</c>, in precedence order.</param>
/// <param name="ScanParents">Vendor directories whose <b>immediate children</b> are each a candidate JDK
/// home (e.g. <c>%ProgramFiles%\Eclipse Adoptium</c> holds <c>jdk-17…</c>, <c>jdk-21…</c>).</param>
/// <param name="DirectHomes">Paths that are themselves a JDK home, not a parent of several — an IDE's
/// bundled runtime, like Android Studio's <c>jbr</c>.</param>
public sealed record JavaSearchContext(
    IReadOnlyList<string> PathDirectories,
    IReadOnlyList<string> ScanParents,
    IReadOnlyList<string> DirectHomes)
{
    /// <summary>
    /// Build a context from this process's environment. <paramref name="extraPathDirectories"/> is searched
    /// <b>before</b> the process <c>PATH</c> — the App passes the freshly-read user <c>PATH</c> there, for
    /// the same reason the CLI locator does: an installer updates the registry, not this running process's
    /// copy of the environment.
    /// </summary>
    public static JavaSearchContext FromEnvironment(IReadOnlyList<string>? extraPathDirectories = null)
    {
        var pathDirs = new List<string>();
        if (extraPathDirectories is not null) pathDirs.AddRange(extraPathDirectories);
        pathDirs.AddRange(CliSearchContext.SplitPath(Environment.GetEnvironmentVariable("PATH")));

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // The directories the mainstream JDK distributors install under on Windows. Each holds one folder
        // per installed version, so their children are the candidates. Missing ones cost nothing — the probe
        // returns empty for a parent that isn't there.
        string[] parents =
        [
            Path.Combine(pf, "Java"),
            Path.Combine(pf, "Eclipse Adoptium"),
            Path.Combine(pf, "Eclipse Foundation"),
            Path.Combine(pf, "AdoptOpenJDK"),
            Path.Combine(pf, "Microsoft"),
            Path.Combine(pf, "Amazon Corretto"),
            Path.Combine(pf, "Zulu"),
            Path.Combine(pf, "BellSoft"),
            Path.Combine(pf, "SapMachine"),
            Path.Combine(pf, "Semeru"),
            Path.Combine(pf, "RedHat"),
            Path.Combine(pfx86, "Java"),
            Path.Combine(localAppData, "Programs", "Eclipse Adoptium"),
            // IntelliJ / Gradle download toolchains into the user profile.
            Path.Combine(userProfile, ".jdks"),
            Path.Combine(userProfile, ".gradle", "jdks"),
        ];

        // Runtimes that live at a fixed path rather than under a versioned parent — an IDE bundling its own.
        string[] direct =
        [
            Path.Combine(pf, "Android", "Android Studio", "jbr"),
            Path.Combine(pf, "Android", "Android Studio", "jre"),
            Path.Combine(pfx86, "Android", "Android Studio", "jbr"),
            Path.Combine(localAppData, "Programs", "Android Studio", "jbr"),
        ];

        return new JavaSearchContext(pathDirs, parents, direct);
    }
}
