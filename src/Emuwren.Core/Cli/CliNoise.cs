namespace Emuwren.Core.Cli;

/// <summary>
/// Recognises the diagnostics the Android CLI emits on <b>every</b> invocation regardless of outcome, so
/// they can be dropped before anything reaches the user.
///
/// The CLI tries to publish usage analytics on each run. In an environment where that call can't complete
/// — a corporate TLS-inspecting proxy, an offline machine, a blocked endpoint — it prints a failure and a
/// PKIX certificate-chain error to stderr and then carries on and does the job perfectly. Surfacing those
/// would mean every successful action in Emuwren reported an alarming security error, so they are
/// filtered. Anything not matched here is treated as a genuine problem and shown verbatim.
/// </summary>
public static class CliNoise
{
    /// <summary>
    /// Substrings that mark a stderr line as analytics/TLS noise rather than a diagnostic. Matched
    /// case-insensitively anywhere in the line, because the CLI wraps and prefixes these inconsistently.
    /// </summary>
    static readonly string[] Fragments =
    [
        "Failure publishing analytics",
        "certificate_unknown",
        "PKIX path building failed",
        "unable to find valid certification path",
        "SunCertPathBuilderException",
    ];

    /// <summary>True when this stderr line is known noise and should be discarded.</summary>
    public static bool IsNoise(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return true;

        foreach (var fragment in Fragments)
            if (line.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    /// <summary>Drop every noise line from <paramref name="lines"/>, preserving order.</summary>
    public static IReadOnlyList<string> Strip(IEnumerable<string> lines)
        => lines.Where(l => !IsNoise(l)).ToArray();
}
