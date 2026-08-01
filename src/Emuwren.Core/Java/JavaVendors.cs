namespace Emuwren.Core.Java;

/// <summary>
/// Best-effort mapping from the fingerprints a JDK leaves in its <c>release</c> file, its
/// <c>java -version</c> banner, or its install path onto a friendly distributor name. Purely cosmetic —
/// nothing decides behaviour on the vendor, so a miss just means the version shows without a name.
/// </summary>
public static class JavaVendors
{
    // Ordered most-specific first: "Temurin" and "Adoptium" must be tried before the generic "OpenJDK"
    // that appears in almost every banner, or every build would read as a bare OpenJDK.
    static readonly (string Needle, string Name)[] Fingerprints =
    [
        ("Temurin", "Eclipse Temurin"),
        ("Adoptium", "Eclipse Temurin"),
        ("AdoptOpenJDK", "AdoptOpenJDK"),
        ("Corretto", "Amazon Corretto"),
        ("Zulu", "Azul Zulu"),
        ("Liberica", "BellSoft Liberica"),
        ("BellSoft", "BellSoft Liberica"),
        ("GraalVM", "GraalVM"),
        ("SapMachine", "SapMachine"),
        ("Semeru", "IBM Semeru"),
        ("OpenJ9", "IBM Semeru"),
        ("JBR", "JetBrains Runtime"),
        ("JetBrains", "JetBrains Runtime"),
        ("Android Studio", "JetBrains Runtime"),
        ("Microsoft", "Microsoft"),
        // Oracle's own builds and the classic HotSpot banner. Tried last, because these strings are the
        // most generic — a distro-specific needle above should win when both are present.
        ("HotSpot", "Oracle"),
        ("Java(TM)", "Oracle"),
        ("Oracle", "Oracle"),
    ];

    /// <summary>The first distributor whose fingerprint appears in <paramref name="text"/>, or null.</summary>
    public static string? Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        foreach (var (needle, name) in Fingerprints)
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return name;

        return null;
    }
}
