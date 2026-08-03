namespace Emuwren.Core.Java;

/// <summary>
/// A JDK's version, reduced to the one number that matters here — the feature release (8, 11, 17, 21) —
/// alongside the full string to show the user.
///
/// Two numbering schemes have to be understood. Java 9 onwards is straightforward: the first component is
/// the feature version, so <c>17.0.9</c> is Java 17. Java 8 and earlier used a <c>1.x</c> prefix, where
/// <c>1.8.0_202</c> is Java 8 — the "1." is decoration and the <b>second</b> component is the real version.
/// Getting that wrong would read every Java 8 install as "Java 1", and quietly flag it the wrong way in the
/// too-old check.
/// </summary>
/// <param name="Feature">The feature release (8, 11, 17, 21…), or null if no number could be read.</param>
/// <param name="Display">The full version exactly as printed, e.g. "17.0.9" or "1.8.0_202".</param>
public sealed record JavaVersion(int? Feature, string Display)
{
    /// <summary>Parse a raw version string, or null if there's no version in it at all.</summary>
    public static JavaVersion? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var display = raw.Trim().Trim('"').Trim();
        if (display.Length == 0) return null;

        // Split on every separator a version might use, so "1.8.0_202" and "17.0.9+9" both reduce cleanly.
        var parts = display.Split('.', '_', '+', '-', ' ');
        int? feature = null;
        if (parts.Length > 0 && int.TryParse(parts[0], out var first))
            // The legacy "1.x" scheme: the real feature version is the second component (1.8 → 8).
            feature = first == 1 && parts.Length > 1 && int.TryParse(parts[1], out var legacy) ? legacy : first;

        return new JavaVersion(feature, display);
    }

    /// <summary>
    /// At least feature release <paramref name="minimum"/>. A version we <b>couldn't</b> read counts as new
    /// enough on purpose — the too-old warning should only fire when we actually know a JDK is old, never on
    /// a version string we failed to parse.
    /// </summary>
    public bool AtLeast(int minimum) => Feature is null || Feature >= minimum;
}
