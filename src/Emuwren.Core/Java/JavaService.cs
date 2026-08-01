using Emuwren.Core.Env;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Java;

/// <summary>
/// Reads what Java the machine has: the <c>JAVA_HOME</c> variable, the <c>java</c> a terminal resolves
/// through the <c>PATH</c>, and every JDK it can find installed. Read-only — it never changes anything, and
/// deliberately reads versions from each JDK's <c>release</c> file rather than launching it. The one place a
/// process is spawned is a <c>java</c> shim with no release file beside it (Oracle's <c>javapath</c>), where
/// asking the JVM is the only way to learn its version.
/// </summary>
public sealed class JavaService(
    IEnvironmentEditor editor,
    IFileProbe probe,
    IProcessRunner runner,
    Func<JavaSearchContext> searchContext)
{
    /// <summary>The variable most Java tooling and Gradle read to pick a JDK.</summary>
    public const string JavaHomeVar = "JAVA_HOME";

    /// <summary>Older/alternative names some tools still read. Surfaced when set, never written.</summary>
    public const string JdkHomeVar = "JDK_HOME";
    public const string JreHomeVar = "JRE_HOME";

    static readonly string[] OtherVariableNames = [JdkHomeVar, JreHomeVar];

    /// <summary>Take a snapshot. Blocking (it may shell out once, in the shim case) — call it off the UI thread.</summary>
    public JavaReport Read(CancellationToken cancellationToken = default)
    {
        var context = searchContext();

        var javaHome = editor.GetEffectiveVariable(JavaHomeVar);
        var javaHomeRelease = javaHome is { Length: > 0 } ? ReadJdk(javaHome) : null;

        var runtimeExe = ResolveRuntime(context.PathDirectories);
        var (runtimeVersion, runtimeVendor) = runtimeExe is null
            ? (null, null)
            : DescribeRuntime(runtimeExe, cancellationToken);

        var otherVars = OtherVariableNames
            .Select(name => (name, value: editor.GetEffectiveVariable(name)))
            .Where(v => v.value is { Length: > 0 })
            .Select(v => new JavaVar(v.name, v.value!, Agrees(v.value!, javaHome)))
            .ToArray();

        return new JavaReport(
            JavaHome: javaHome,
            JavaHomeScope: ScopeOf(JavaHomeVar),
            JavaHomeExists: javaHome is { Length: > 0 } && probe.DirectoryExists(javaHome),
            JavaHomeIsJdk: javaHomeRelease is not null,
            JavaHomeVersion: javaHomeRelease?.Version,
            JavaHomeVendor: javaHomeRelease?.Vendor,
            RuntimePath: runtimeExe,
            RuntimeVersion: runtimeVersion,
            RuntimeVendor: runtimeVendor,
            Installed: Discover(context, javaHome, runtimeExe),
            OtherVars: otherVars);
    }

    /// <summary>A JDK's <c>release</c> details, or null if <paramref name="home"/> isn't a JDK at all. Note
    /// it's still a JDK (non-null) when the release file is missing — the version just comes back unknown.</summary>
    JavaRelease? ReadJdk(string home)
        => probe.FileExists(Path.Combine(home, "bin", "java.exe"))
            ? JavaRelease.Parse(probe.ReadFileText(Path.Combine(home, "release")))
            : null;

    /// <summary>The first <c>java.exe</c> on the search path, or null.</summary>
    string? ResolveRuntime(IReadOnlyList<string> pathDirectories)
    {
        foreach (var dir in pathDirectories)
        {
            var candidate = Path.Combine(dir, "java.exe");
            if (probe.FileExists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>
    /// Version and vendor of a resolved <c>java.exe</c>. Read from the <c>release</c> file beside it when
    /// there is one (no process spawned); otherwise — a bare shim — fall back to asking the JVM, reading
    /// <b>stderr</b>, where <c>java -version</c> actually prints.
    /// </summary>
    (JavaVersion?, string?) DescribeRuntime(string exe, CancellationToken cancellationToken)
    {
        if (HomeOf(exe) is { Length: > 0 } home)
        {
            var release = JavaRelease.Parse(probe.ReadFileText(Path.Combine(home, "release")));
            if (release.Version is not null) return (release.Version, release.Vendor ?? JavaVendors.Detect(home));
        }

        try
        {
            var result = runner.Run(exe, ["-version"], workingDirectory: null, cancellationToken);
            var parsed = JavaVersionCommand.Parse([.. result.ErrLines, .. result.OutLines]);
            return (parsed.Version, parsed.Vendor);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A shim that won't run, or vanished between resolving and asking — report it on the PATH with
            // an unknown version rather than failing the whole snapshot.
            return (null, null);
        }
    }

    IReadOnlyList<JavaInstallation> Discover(JavaSearchContext context, string? javaHome, string? runtimeExe)
    {
        var homes = new List<string>();
        foreach (var parent in context.ScanParents)
            homes.AddRange(probe.Directories(parent, "*"));
        homes.AddRange(context.DirectHomes);
        if (javaHome is { Length: > 0 }) homes.Add(javaHome);
        if (runtimeExe is not null && HomeOf(runtimeExe) is { Length: > 0 } runtimeHome)
            homes.Add(runtimeHome);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<JavaInstallation>();
        foreach (var home in homes)
        {
            var normal = home.TrimEnd('\\', '/');
            if (!seen.Add(normal)) continue;
            if (ReadJdk(home) is not { } release) continue;

            found.Add(new JavaInstallation(normal, release.Vendor ?? JavaVendors.Detect(normal), release.Version));
        }

        return found
            .OrderByDescending(j => j.Version?.Feature ?? 0)
            .ThenBy(j => j.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>The JDK home for a <c>&lt;home&gt;\bin\java.exe</c> — two directories up.</summary>
    static string? HomeOf(string javaExe)
    {
        var bin = Path.GetDirectoryName(javaExe);
        return bin is null ? null : Path.GetDirectoryName(bin);
    }

    VariableScope ScopeOf(string name)
    {
        if (editor.GetUserVariable(name) is { Length: > 0 }) return VariableScope.User;
        if (editor.GetMachineVariable(name) is { Length: > 0 }) return VariableScope.Machine;
        return VariableScope.NotSet;
    }

    static bool Agrees(string value, string? javaHome)
        => javaHome is { Length: > 0 }
           && string.Equals(value.TrimEnd('\\', '/'), javaHome.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
