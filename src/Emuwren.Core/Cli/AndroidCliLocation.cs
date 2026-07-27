namespace Emuwren.Core.Cli;

/// <summary>How the Android CLI executable was found — shown on Home so the user knows which copy is
/// being driven when there's more than one on the machine.</summary>
public enum CliDiscovery
{
    /// <summary>Not found anywhere Emuwren looked.</summary>
    NotFound,

    /// <summary>An explicit path from <see cref="AndroidCliLocator.OverrideEnvVar"/>.</summary>
    EnvOverride,

    /// <summary>On the <c>PATH</c> — the normal case, and the one a terminal would also resolve.</summary>
    Path,

    /// <summary>In winget's package directory but not on the <c>PATH</c> yet (a fresh install, before
    /// the environment change reaches running processes).</summary>
    WingetPackage,

    /// <summary>In the per-user install directory Google's <c>install.cmd</c> writes to.</summary>
    LocalInstall,
}

/// <summary>
/// Where the Android CLI is (or isn't). <see cref="ExecutablePath"/> is null exactly when
/// <see cref="Discovery"/> is <see cref="CliDiscovery.NotFound"/>.
/// </summary>
public sealed record AndroidCliLocation(string? ExecutablePath, CliDiscovery Discovery)
{
    /// <summary>Nothing found.</summary>
    public static readonly AndroidCliLocation Missing = new(null, CliDiscovery.NotFound);

    public bool Found => ExecutablePath is not null;

    /// <summary>
    /// True when the CLI exists but a terminal wouldn't find it — worth telling the user, because
    /// Emuwren will work and their shell won't.
    /// </summary>
    public bool FoundButNotOnPath => Found && Discovery is CliDiscovery.WingetPackage or CliDiscovery.LocalInstall;

    /// <summary>A short phrase for the UI, e.g. "on your PATH".</summary>
    public string DiscoveryLabel => Discovery switch
    {
        CliDiscovery.EnvOverride => $"from {AndroidCliLocator.OverrideEnvVar}",
        CliDiscovery.Path => "on your PATH",
        CliDiscovery.WingetPackage => "installed by winget, but not on your PATH",
        CliDiscovery.LocalInstall => "installed for your user, but not on your PATH",
        _ => "not installed",
    };
}
