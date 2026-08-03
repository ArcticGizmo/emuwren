namespace Emuwren.Core.Java;

/// <summary>
/// What a JDK's <c>release</c> file says about itself. Every JDK 9+ (and 8u onwards) drops one in its home
/// directory — a handful of <c>KEY="value"</c> lines — so reading it tells us the version and distributor
/// <b>without launching the JVM</b>, which is the whole point: a Home refresh can enumerate every installed
/// JDK from disk alone, with no processes spawned.
///
/// <code>
/// IMPLEMENTOR="Eclipse Adoptium"
/// IMPLEMENTOR_VERSION="Temurin-17.0.9+9"
/// JAVA_VERSION="17.0.9"
/// OS_ARCH="x86_64"
/// </code>
/// </summary>
/// <param name="Version">The parsed <c>JAVA_VERSION</c>, or null if it wasn't present.</param>
/// <param name="Vendor">A friendly distributor name from <c>IMPLEMENTOR</c> (mapped through
/// <see cref="JavaVendors"/>), or null.</param>
public sealed record JavaRelease(JavaVersion? Version, string? Vendor)
{
    /// <summary>Nothing could be read (missing file, or not a real release file).</summary>
    public static readonly JavaRelease Empty = new(null, null);

    public static JavaRelease Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty;

        string? version = null, implementor = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"').Trim();
            if (value.Length == 0) continue;

            switch (key)
            {
                case "JAVA_VERSION": version = value; break;
                case "IMPLEMENTOR": implementor = value; break;
            }
        }

        // Prefer the plain IMPLEMENTOR ("Eclipse Adoptium"), but fall back to matching its text against the
        // known fingerprints so an unusual spelling still resolves to a tidy name.
        return new JavaRelease(JavaVersion.Parse(version), JavaVendors.Detect(implementor) ?? implementor);
    }
}
