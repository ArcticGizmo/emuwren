namespace Emuwren.Core.Cli;

/// <summary>
/// What <c>android info</c> reports. Its output is a short block of <c>key: value</c> lines:
///
/// <code>
/// sdk: C:\Users\you\AppData\Local\Android\Sdk
/// version: 1.0.15857036
/// launcher_version: 1.0.15857036
/// </code>
///
/// <see cref="Version"/> and <see cref="LauncherVersion"/> differ because <c>android.exe</c> is a small
/// launcher that runs a separately-updated payload (a bundled JRE and <c>main.jar</c> under
/// <c>%USERPROFILE%\.android\cli\bundles</c>). A mismatch means <c>android update</c> has fetched a new
/// payload that the installed launcher hasn't caught up with — harmless, but worth showing.
/// </summary>
public sealed record AndroidCliInfo(string? SdkPath, string? Version, string? LauncherVersion)
{
    /// <summary>Nothing could be read.</summary>
    public static readonly AndroidCliInfo Unknown = new(null, null, null);

    /// <summary>True when the launcher and the payload report different versions.</summary>
    public bool VersionsDisagree =>
        Version is { Length: > 0 } && LauncherVersion is { Length: > 0 } && Version != LauncherVersion;

    /// <summary>
    /// Parse the <c>key: value</c> block. Unknown keys are ignored (so a future CLI adding a line can't
    /// break this), and lines without a colon are skipped. Values containing colons — every Windows path
    /// does — survive, because only the first colon splits.
    /// </summary>
    public static AndroidCliInfo Parse(IEnumerable<string> lines)
    {
        string? sdk = null, version = null, launcher = null;

        foreach (var line in lines)
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (value.Length == 0) continue;

            switch (key.ToLowerInvariant())
            {
                case "sdk": sdk = value; break;
                case "version": version = value; break;
                case "launcher_version": launcher = value; break;
            }
        }

        return new AndroidCliInfo(sdk, version, launcher);
    }
}
