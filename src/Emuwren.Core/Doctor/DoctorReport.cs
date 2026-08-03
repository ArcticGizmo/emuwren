using Emuwren.Core.Cli;
using Emuwren.Core.Env;
using Emuwren.Core.Java;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Doctor;

/// <summary>How a single check came out.</summary>
public enum CheckState
{
    /// <summary>All good.</summary>
    Ok,

    /// <summary>Works, but something is off and worth knowing.</summary>
    Warning,

    /// <summary>Broken — the thing this check covers won't work until it's fixed.</summary>
    Problem,
}

/// <summary>What Emuwren can do about a failing check. The UI maps this to a button.</summary>
public enum CheckFix
{
    None,
    InstallCli,
    UpdateCli,
    SetAndroidHome,
    AddPlatformToolsToPath,
}

/// <summary>
/// One row on Home: a title, the state, a sentence explaining it, and optionally an offered fix.
/// </summary>
/// <param name="Id">Stable key, so the UI can find a specific row.</param>
/// <param name="Title">Short label, e.g. "Android CLI".</param>
/// <param name="State">Ok / Warning / Problem.</param>
/// <param name="Detail">One sentence the user reads. Concrete — a version, a reason.</param>
/// <param name="Fix">What Emuwren offers to do about it.</param>
/// <param name="Path">The filesystem path this check is about, if it has one. Kept out of
/// <paramref name="Detail"/> and rendered on its own line: these run to sixty-odd characters, and inlined
/// they push the sentence around them onto a second line and are hard to pick out or copy.</param>
/// <param name="Bullets">A list of preformatted lines shown under the detail, for a check that's about
/// several things at once rather than one — the installed JDKs. Each is rendered monospaced on its own
/// line, the same treatment <paramref name="Path"/> gets, because they carry paths too.</param>
public sealed record DoctorCheck(
    string Id,
    string Title,
    CheckState State,
    string Detail,
    CheckFix Fix = CheckFix.None,
    string? Path = null,
    IReadOnlyList<string>? Bullets = null)
{
    public bool HasFix => Fix != CheckFix.None;

    public bool HasPath => !string.IsNullOrWhiteSpace(Path);

    public bool HasBullets => Bullets is { Count: > 0 };
}

/// <summary>Every check, plus the raw data the fixes need.</summary>
/// <param name="Checks">The rows, in the order they should be shown.</param>
/// <param name="Cli">Where the CLI is.</param>
/// <param name="Info">What it reports about itself.</param>
/// <param name="Environment">The environment snapshot.</param>
/// <param name="SuggestedAndroidHome">The SDK path the CLI itself reports — the right default when
/// offering to set <c>ANDROID_HOME</c>, because it's where the CLI is already putting packages.</param>
public sealed record DoctorReport(
    IReadOnlyList<DoctorCheck> Checks,
    AndroidCliLocation Cli,
    AndroidCliInfo Info,
    EnvironmentReport Environment,
    string? SuggestedAndroidHome)
{
    /// <summary>Nothing is broken (warnings are fine).</summary>
    public bool AllClear => Checks.All(c => c.State != CheckState.Problem);

    /// <summary>How many checks are outright broken — drives the nav badge.</summary>
    public int ProblemCount => Checks.Count(c => c.State == CheckState.Problem);
}

/// <summary>
/// Builds the Home dashboard: asks the CLI where it is and what it thinks, reads the environment, and
/// turns both into a list of plain-English checks with fixes attached.
/// </summary>
public sealed class DoctorService(AndroidCliService cli, EnvironmentService environment, IFileProbe probe, JavaService java)
{
    public const string CliInstalledId = "cli.installed";
    public const string CliOnPathId = "cli.path";
    public const string CliVersionId = "cli.version";
    public const string AndroidHomeId = "env.androidHome";
    public const string PlatformToolsId = "env.platformTools";
    public const string AdbId = "sdk.adb";
    public const string LegacyRootId = "env.legacyRoot";

    /// <summary>Run every check. Blocking (it shells out to the CLI) — call it off the UI thread.</summary>
    public DoctorReport Run(CancellationToken cancellationToken = default)
    {
        var location = cli.Locate();
        var info = location.Found ? cli.ReadInfo(cancellationToken) : AndroidCliInfo.Unknown;
        var env = environment.Read();
        var javaReport = java.Read(cancellationToken);

        var checks = new List<DoctorCheck>();
        checks.Add(CliInstalled(location, info));
        if (location.FoundButNotOnPath) checks.Add(CliNotOnPath(location));
        if (info.VersionsDisagree) checks.Add(CliVersionMismatch(info));
        checks.Add(AndroidHome(env, info));
        checks.Add(PlatformTools(env));
        checks.Add(Adb(env));
        if (env.LegacyDisagrees) checks.Add(LegacyRoot(env));

        // Java: an Android concern (the emulator, sdkmanager and avdmanager all need a JDK) but not one
        // Emuwren installs, so these rows inform and warn — none is ever a hard Problem that lights the nav
        // badge over something the app can't fix.
        checks.AddRange(JavaChecks.For(javaReport));

        return new DoctorReport(checks, location, info, env, info.SdkPath);
    }

    static DoctorCheck CliInstalled(AndroidCliLocation location, AndroidCliInfo info)
        => location.Found
            ? new DoctorCheck(CliInstalledId, "Android CLI", CheckState.Ok,
                info.Version is { Length: > 0 } v ? $"v{v}, installed at" : "Installed at",
                CheckFix.UpdateCli, location.ExecutablePath)
            : new DoctorCheck(CliInstalledId, "Android CLI", CheckState.Problem,
                "Not installed. Emuwren can install it for you — nothing here needs admin rights.",
                CheckFix.InstallCli);

    static DoctorCheck CliNotOnPath(AndroidCliLocation location)
        => new(CliOnPathId, "CLI on your PATH", CheckState.Warning,
            $"Emuwren found it ({location.DiscoveryLabel}), but a new terminal won't. " +
            "That usually sorts itself out after a sign-out, or once the installer's PATH change reaches new processes.");

    static DoctorCheck CliVersionMismatch(AndroidCliInfo info)
        => new(CliVersionId, "CLI version", CheckState.Warning,
            $"The launcher reports v{info.LauncherVersion} but the payload is v{info.Version}. Harmless, but they normally match.");

    static DoctorCheck AndroidHome(EnvironmentReport env, AndroidCliInfo info)
    {
        if (env.AndroidHome is not { Length: > 0 })
        {
            var suggestion = info.SdkPath is { Length: > 0 } sdk ? sdk : null;
            return new DoctorCheck(AndroidHomeId, "ANDROID_HOME", CheckState.Problem,
                "Not set. Most Android tooling reads this to find the SDK."
                + (suggestion is null ? "" : " The CLI is already using:"),
                CheckFix.SetAndroidHome, suggestion);
        }

        // A machine-wide value can't be edited without elevation, so say where it came from — otherwise
        // "Change…" would look like it edits the original when it actually adds a user-scope override.
        var scope = env.AndroidHomeIsMachineWide
            ? " (set for the whole machine, so Emuwren would add a user-level override rather than edit it)"
            : "";

        if (!env.AndroidHomeExists)
            return new DoctorCheck(AndroidHomeId, "ANDROID_HOME", CheckState.Problem,
                $"Set, but that folder doesn't exist{scope}:", CheckFix.SetAndroidHome, env.AndroidHome);

        if (!env.AndroidHomeLooksLikeSdk)
            return new DoctorCheck(AndroidHomeId, "ANDROID_HOME", CheckState.Warning,
                $"That folder exists but doesn't look like an SDK — no platforms, platform-tools, or licences in it{scope}:",
                CheckFix.SetAndroidHome, env.AndroidHome);

        return new DoctorCheck(AndroidHomeId, "ANDROID_HOME", CheckState.Ok,
            env.AndroidHomeIsMachineWide ? "Set for the whole machine, to:" : "Set to:",
            CheckFix.SetAndroidHome, env.AndroidHome);
    }

    static DoctorCheck PlatformTools(EnvironmentReport env)
    {
        if (!env.PathReadable)
            return new DoctorCheck(PlatformToolsId, "platform-tools on your PATH", CheckState.Warning,
                "Emuwren couldn't read your PATH from the registry, so it won't offer to change it.");

        // A machine-wide entry already does the job, and Emuwren can neither remove it (elevation) nor
        // usefully duplicate it — so this row is informational, with no action attached.
        if (env.PlatformToolsIsMachineWide)
            return new DoctorCheck(PlatformToolsId, "platform-tools on your PATH", CheckState.Ok,
                "On the machine-wide PATH, so adb works everywhere. Emuwren leaves that alone.");

        if (env.PlatformToolsOnPath)
            return new DoctorCheck(PlatformToolsId, "platform-tools on your PATH", CheckState.Ok,
                "adb and the other platform tools are on your user PATH.",
                CheckFix.AddPlatformToolsToPath);

        return new DoctorCheck(PlatformToolsId, "platform-tools on your PATH", CheckState.Problem,
            $"Not on your PATH, so adb won't run from a terminal. Emuwren can add {EnvironmentService.PlatformToolsEntry} — no admin needed.",
            CheckFix.AddPlatformToolsToPath);
    }

    DoctorCheck Adb(EnvironmentReport env)
    {
        // Checked against the filesystem rather than the PATH: this asks whether adb *exists* in the SDK,
        // which is an SDK-packages question (fix it on the SDK page), not an environment one.
        if (env.AndroidHome is not { Length: > 0 } home)
            return new DoctorCheck(AdbId, "adb", CheckState.Warning,
                "Can't tell — ANDROID_HOME isn't set, so there's nowhere to look for it.");

        var adb = Path.Combine(home, "platform-tools", "adb.exe");
        return probe.FileExists(adb)
            ? new DoctorCheck(AdbId, "adb", CheckState.Ok, "Present at:", CheckFix.None, adb)
            : new DoctorCheck(AdbId, "adb", CheckState.Problem,
                "The platform-tools package isn't installed, so Emuwren can't talk to devices or emulators. Install it from the SDK page.");
    }

    static DoctorCheck LegacyRoot(EnvironmentReport env)
        => new(LegacyRootId, "ANDROID_SDK_ROOT", CheckState.Warning,
            "Also set, and it disagrees with ANDROID_HOME. It's deprecated and tools differ on which " +
            "wins — consider clearing it. Emuwren leaves it alone. It points at:",
            CheckFix.None, env.LegacySdkRoot);
}
