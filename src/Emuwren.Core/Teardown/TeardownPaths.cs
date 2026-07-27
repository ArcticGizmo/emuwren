namespace Emuwren.Core.Teardown;

/// <summary>
/// The real directories teardown may delete, as data rather than as environment lookups.
/// </summary>
/// <remarks>
/// <para>
/// This exists so a test can never be pointed at the developer's actual home directory. Every path teardown
/// deletes recursively comes from here, and <see cref="ForThisMachine"/> — the only thing that resolves the
/// real ones — is called from exactly one place, the composition root. A test that constructs this with real
/// paths is a bug in the test.
/// </para>
/// <para>
/// The CLI's payload location is <b>not</b> a single fixed path: version 1.0 has been observed keeping it in
/// <c>.android\cli\bundles\&lt;hash&gt;\</c> (a JRE plus a ~50 MB <c>main.jar</c>) and, after the launcher
/// migrated itself, in <c>.android\bin\android-cli.exe</c> (~81 MB) with a separate <c>.android\cache</c> of
/// repository XML. So all three are listed as candidates and whichever exist get removed — a single
/// hardcoded path silently stopped matching reality once already.
/// </para>
/// </remarks>
/// <param name="AndroidUserHome"><c>%USERPROFILE%\.android</c>.</param>
/// <param name="LocalAppDataAndroid"><c>%LOCALAPPDATA%\Android</c> — normally the SDK's parent.</param>
public sealed record TeardownPaths(string AndroidUserHome, string LocalAppDataAndroid)
{
    /// <summary>
    /// The real paths for this machine. <b>Only the composition root may call this.</b>
    /// </summary>
    public static TeardownPaths ForThisMachine() => new(
        AndroidUserHome: Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android"),
        LocalAppDataAndroid: Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android"));

    /// <summary>
    /// Where the CLI keeps its own payload and caches, across the layouts it has used.
    /// </summary>
    public IReadOnlyList<string> CliDataCandidates =>
    [
        Path.Combine(AndroidUserHome, "bin"),     // current: android-cli.exe
        Path.Combine(AndroidUserHome, "cache"),   // current: repository XML cache
        Path.Combine(AndroidUserHome, "cli"),     // legacy: bundles/<hash>/{jre,main.jar}
    ];

    /// <summary>
    /// Files under <c>.android</c> that are deliberately <b>never</b> deleted, and why. Not merely omitted —
    /// listed, so the UI can tell the user what it's leaving behind.
    /// </summary>
    public static IReadOnlyList<(string Name, string Why)> Preserved =>
    [
        ("debug.keystore", "the key your debug builds are signed with — losing it means installed debug apps can't be updated, only uninstalled"),
        ("adbkey", "the key devices have authorised — losing it means re-accepting the USB debugging prompt on every physical device"),
    ];
}
