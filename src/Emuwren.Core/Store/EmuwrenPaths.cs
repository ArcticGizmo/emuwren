namespace Emuwren.Core.Store;

/// <summary>
/// The machine-local store layout (default root <c>%LOCALAPPDATA%\emuwren</c>, or
/// <c>emuwren (Dev)</c> for a dev instance — see <see cref="AppProfile"/>). An interface so tests can
/// point it at a temp dir and the Core stays OS-agnostic.
/// </summary>
public interface IEmuwrenPaths
{
    /// <summary>Root of the store.</summary>
    string Root { get; }

    /// <summary>The user-settings file.</summary>
    string SettingsFile { get; }

    /// <summary>Cached SDK catalogue, so the SDK page can render before the CLI has been re-queried.</summary>
    string SdkCacheFile { get; }

    /// <summary>
    /// The system-image API levels scraped from the last package fetch — a tiny list the Projects "define
    /// emulator" dropdown reads without re-deriving the whole catalogue.
    /// </summary>
    string ApiLevelsFile { get; }

    /// <summary>Cached <c>android info</c>, so Home's checks don't pay the CLI's ~1s JRE launch every load.</summary>
    string CliInfoCacheFile { get; }

    /// <summary>
    /// Where emulator screenshots are saved. Lives in the store (a sibling of <see cref="SettingsFile"/>)
    /// rather than the working directory, so an installed build writes to a stable per-user location
    /// instead of <c>%LOCALAPPDATA%\Emuwren\current</c> — which Velopack replaces on every update.
    /// </summary>
    string CapturesDir { get; }
}

/// <summary>Filesystem implementation of <see cref="IEmuwrenPaths"/>.</summary>
public sealed class EmuwrenPaths : IEmuwrenPaths
{
    public EmuwrenPaths(string? root = null)
        => Root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppProfile.DataFolderName);

    public string Root { get; }
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string SdkCacheFile => Path.Combine(Root, "sdk-catalog.json");
    public string ApiLevelsFile => Path.Combine(Root, "api-levels.json");
    public string CliInfoCacheFile => Path.Combine(Root, "cli-info.json");
    public string CapturesDir => Path.Combine(Root, "captures");
}
