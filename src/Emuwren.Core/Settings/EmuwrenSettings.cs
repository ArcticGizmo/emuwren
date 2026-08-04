namespace Emuwren.Core.Settings;

/// <summary>Which release channel SDK package listings and installs use.</summary>
public enum SdkChannel
{
    Stable,
    Beta,
    Canary,
}

/// <summary>
/// User-configurable, machine-local settings (persisted to <c>%LOCALAPPDATA%\emuwren\settings.json</c>).
/// </summary>
public sealed class EmuwrenSettings
{
    /// <summary>Show the "what's new" changelog window on the first launch after an update.</summary>
    public bool ShowChangelogOnUpdate { get; set; } = true;

    /// <summary>
    /// The app version that last ran here — used to pick the "what's new" entries. Null on a fresh
    /// install (nothing to diff against). Updated to the running version once the check has run.
    /// </summary>
    public string? LastSeenVersion { get; set; }

    /// <summary>
    /// Which channel the SDK page lists and installs from. Maps to the CLI's <c>--beta</c> /
    /// <c>--canary</c> flags; <see cref="SdkChannel.Stable"/> passes neither.
    /// </summary>
    public SdkChannel Channel { get; set; } = SdkChannel.Stable;

    /// <summary>
    /// An explicit SDK path to pass as <c>--sdk</c>, overriding whatever the CLI would pick. Null (the
    /// default) means "let the CLI decide", which is what <c>ANDROID_HOME</c> is for.
    /// </summary>
    public string? SdkPathOverride { get; set; }

    /// <summary>How many logcat lines the debug view keeps before dropping the oldest.</summary>
    public int LogcatBufferLines { get; set; } = DefaultLogcatBufferLines;

    public const int DefaultLogcatBufferLines = 5_000;
    public const int MinLogcatBufferLines = 100;
    public const int MaxLogcatBufferLines = 200_000;

    /// <summary>
    /// Absolute paths of the <c>emuwren.json</c> project files the Projects page remembers. Just a list of
    /// where the files are — the files themselves are the projects (see <c>docs/projects-plan.md</c>), so
    /// this holds no project data, only the breadcrumbs back to them.
    /// </summary>
    public List<string> KnownProjects { get; set; } = [];

    public EmuwrenSettings Clone() => new()
    {
        ShowChangelogOnUpdate = ShowChangelogOnUpdate,
        LastSeenVersion = LastSeenVersion,
        Channel = Channel,
        SdkPathOverride = SdkPathOverride,
        LogcatBufferLines = LogcatBufferLines,
        KnownProjects = [.. KnownProjects],
    };
}
