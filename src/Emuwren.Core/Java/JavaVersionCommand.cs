namespace Emuwren.Core.Java;

/// <summary>
/// Parses the banner <c>java -version</c> prints. Two things worth knowing about that command:
///
/// <list type="bullet">
/// <item>It writes to <b>stderr</b>, not stdout — a caller that only reads stdout sees nothing.</item>
/// <item>The version sits in double quotes on the first line, and the numbering follows the same two
///   schemes <see cref="JavaVersion"/> handles.</item>
/// </list>
///
/// <code>
/// openjdk version "17.0.9" 2023-10-17
/// OpenJDK Runtime Environment Temurin-17.0.9+9 (build 17.0.9+9)
/// OpenJDK 64-Bit Server VM Temurin-17.0.9+9 (build 17.0.9+9, mixed mode, sharing)
/// </code>
///
/// Only used as a fallback: a JDK we can find on disk is read from its <c>release</c> file instead. This
/// runs when the <c>java</c> on the <c>PATH</c> is a shim with no release file beside it — Oracle's
/// <c>javapath</c> directory being the common case.
/// </summary>
/// <param name="Version">The version from the first line, or null if the banner couldn't be read.</param>
/// <param name="Vendor">A friendly distributor name inferred from the banner, or null.</param>
public sealed record JavaVersionCommand(JavaVersion? Version, string? Vendor)
{
    public static readonly JavaVersionCommand None = new(null, null);

    public static JavaVersionCommand Parse(IEnumerable<string> lines)
    {
        JavaVersion? version = null;
        var banner = new List<string>();

        foreach (var line in lines)
        {
            banner.Add(line);
            // The version line is the one that literally says "version"; take the quoted token from it,
            // so a stray quote elsewhere in the banner can't be mistaken for a version.
            if (version is null
                && line.Contains("version", StringComparison.OrdinalIgnoreCase)
                && Quoted(line) is { } raw)
                version = JavaVersion.Parse(raw);
        }

        return new JavaVersionCommand(version, JavaVendors.Detect(string.Join('\n', banner)));
    }

    static string? Quoted(string line)
    {
        var open = line.IndexOf('"');
        if (open < 0) return null;
        var close = line.IndexOf('"', open + 1);
        return close > open ? line[(open + 1)..close] : null;
    }
}
