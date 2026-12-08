using Emuwren.Core.Cli;
using Emuwren.Core.Doctor;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Java;
using Emuwren.Core.Processes;
using Emuwren.Core.Sdk;
using Emuwren.Core.Settings;
using Emuwren.Core.Setup;
using Emuwren.Core.Store;
using Emuwren.Core.Teardown;

namespace Emuwren.App;

/// <summary>
/// Composition root: wires the real <c>Emuwren.Core</c> graph the UI drives. The UI holds only these
/// services and never re-implements logic. All calls are synchronous/blocking (they shell out to the
/// Android CLI and adb), so ViewModels run them via <see cref="RunAsync"/> off the UI thread.
/// </summary>
public sealed class AppServices
{
    public IEmuwrenPaths Paths { get; }
    public ISettingsStore Settings { get; }
    public IProcessRunner Runner { get; }
    public IFileProbe Files { get; }
    public IEnvironmentEditor EnvironmentEditor { get; }

    public AndroidCliService Cli { get; }
    public EnvironmentService Environment { get; }
    public JavaService Java { get; }
    public DoctorService Doctor { get; }

    /// <summary>Builds the Home page's guided setup flow — the doctor checks plus the two disk-state
    /// questions (are platform-tools + emulator installed, how many system images are there).</summary>
    public SetupService Setup { get; }

    /// <summary>Installed system images, read straight off disk — used by the setup flow and the AVD form.</summary>
    public SystemImageStore SystemImages { get; }

    public SdkService Sdk { get; }

    /// <summary>Last package listing on disk, so the SDK page opens with something on it.</summary>
    public SdkCatalogCache SdkCache { get; }

    /// <summary>The system-image API levels scraped from the last fetch — the "define emulator" dropdown.</summary>
    public ApiLevelStore ApiLevels { get; }
    public EmulatorService Emulators { get; }
    public AdbService Adb { get; }
    public SdkTools Tools { get; }
    public IProcessInspector Processes { get; }

    /// <summary>
    /// Checks and stops the SDK processes that lock files — the adb server and any running emulator. Their
    /// status comes from the process list, never from running adb or the emulator, because asking would start
    /// the very thing this exists to detect.
    /// </summary>
    public AdbServerGuard AdbServer { get; }

    /// <summary>
    /// Reverses setup. <b>Only ever driven by a deliberate user click on the Teardown page</b> — never from
    /// a test, a script, the renderer, or a CLI verb. See the teardown section of CLAUDE.md.
    /// </summary>
    public TeardownService Teardown { get; }

    /// <param name="root">Store root; null means this profile's real store.</param>
    /// <param name="runner">Overrides the process runner (tests and headless renders supply a fake, so
    /// nothing actually shells out).</param>
    /// <param name="environmentEditor">Overrides the environment editor — essential for tests, which must
    /// never touch the real <c>HKCU\Environment</c>.</param>
    /// <param name="files">Overrides filesystem probing.</param>
    /// <param name="avdRoot">Overrides the AVD directory; null means the real one for this user.</param>
    /// <param name="teardownPaths">Overrides the directories teardown deletes. <b>Tests must supply temp
    /// paths</b> — the default resolves the developer's real home directory.</param>
    public AppServices(
        string? root = null,
        IProcessRunner? runner = null,
        IEnvironmentEditor? environmentEditor = null,
        IFileProbe? files = null,
        string? avdRoot = null,
        TeardownPaths? teardownPaths = null,
        IProcessInspector? processes = null)
    {
        Paths = new EmuwrenPaths(root);
        Settings = new FileSettingsStore(Paths);
        Runner = runner ?? new ProcessRunner();
        Files = files ?? new FileProbe();
        EnvironmentEditor = environmentEditor ?? DefaultEnvironmentEditor();

        var locator = new AndroidCliLocator(Files);
        // ANDROID_HOME is handed to every CLI call read fresh from the registry, so the CLI installs into
        // the same SDK that Home and SdkTools probe, however it has changed since Emuwren started.
        var cliRunner = new AndroidCliRunner(Runner, locator, Settings, SearchContext,
            () => EnvironmentEditor.GetEffectiveVariable(EnvironmentService.AndroidHomeVar));
        var cliInfoCache = new CliInfoCache(Paths);
        Cli = new AndroidCliService(cliRunner, new AndroidCliInstaller(Runner, Files, locator, SearchContext),
            cliInfoCache);
        Environment = new EnvironmentService(EnvironmentEditor, Files);
        // Discovery searches the freshly-read user PATH first (same reasoning as the CLI locator), then the
        // usual JDK install locations from the environment.
        Java = new JavaService(EnvironmentEditor, Files, Runner,
            () => JavaSearchContext.FromEnvironment(FreshUserPathDirectories()));
        Doctor = new DoctorService(Cli, Environment, Files, Java);

        // The SDK's own binaries, found under the user's SDK root — the emulator half of the app needs
        // adb and emulator.exe for everything the Android CLI doesn't expose.
        Tools = new SdkTools(Environment, Files, () => Settings.Get().SdkPathOverride);
        // Reads the installed system images off disk under the same root the tools resolve — no network,
        // no adb. Feeds both the AVD form and the Home setup flow's "do you need an image?" step.
        SystemImages = new SystemImageStore(() => Tools.SdkRoot);
        // Detection falls back to the CLI's own SDK path when ANDROID_HOME isn't set yet, so it needs the
        // file probe rather than the ANDROID_HOME-bound SystemImageStore. See SetupService.
        Setup = new SetupService(Doctor, Tools, Files, () => Settings.Get().SdkPathOverride);
        Processes = processes ?? new ProcessInspector();
        // The guard reads the process list rather than asking adb, so checking whether the server is up can
        // never be the thing that starts it.
        AdbServer = new AdbServerGuard(Runner, Tools, Processes);
        Adb = new AdbService(Runner, Tools, AdbServer);

        // Built after the guard because it needs it: replacing a package deletes its directory first, and
        // the CLI crashes rather than reporting when something is running out of it. The CLI's own SDK path
        // is the fallback root — with ANDROID_HOME unset the CLI still works, and that's the state the
        // crash was reported from.
        ApiLevels = new ApiLevelStore(Paths);
        Sdk = new SdkService(cliRunner, Settings,
            new SdkPackageLocks(AdbServer, Tools, () => Cli.ReadInfo().SdkPath), AdbServer, ApiLevels);
        SdkCache = new SdkCatalogCache(Paths);
        var avdStore = new AvdStore(avdRoot);
        Emulators = new EmulatorService(cliRunner, Runner, avdStore, Adb, Tools);
        // The one place the real deletion targets are resolved. Everywhere else takes them as data, so no
        // test can be pointed at a real home directory.
        Teardown = new TeardownService(
            EnvironmentEditor, Environment, Cli, locator, avdStore, Adb, Runner, Files, SearchContext,
            teardownPaths ?? TeardownPaths.ForThisMachine(), AdbServer, SdkCache, cliInfoCache);
    }

    /// <summary>
    /// Where to look for the CLI, rebuilt on every discovery. The freshly-read user <c>PATH</c> goes
    /// first because an installer updates the stored <c>PATH</c> but not this already-running process's
    /// copy of it — re-reading is what lets a just-installed CLI be used without restarting Emuwren.
    /// </summary>
    CliSearchContext SearchContext() => CliSearchContext.FromEnvironment(FreshUserPathDirectories());

    /// <summary>
    /// The user <c>PATH</c> re-read from the registry, split into directories. Empty when it can't be read.
    /// </summary>
    public IReadOnlyList<string> FreshUserPathDirectories()
    {
        var raw = EnvironmentEditor.ReadRawUserPath();
        if (raw is null) return [];
        // Entries can hold %VARS%; expand so they're usable as directories to probe.
        return CliSearchContext.SplitPath(System.Environment.ExpandEnvironmentVariables(raw));
    }

    /// <summary>
    /// Whether <c>platform-tools</c> and the <c>emulator</c> are installed under the <c>ANDROID_HOME</c> /
    /// override root — the cheap, synchronous estimate the shell seeds the nav gate with. It can under-report
    /// (it doesn't see packages under the CLI's own SDK before <c>ANDROID_HOME</c> is set); the authoritative
    /// answer, with that fallback, comes from <see cref="SetupService"/> via the Home page. Cheap disk probes
    /// (see <see cref="SdkTools"/>), so it's safe to re-check on the UI thread whenever state changes.
    /// </summary>
    public bool PlatformToolsAndEmulatorInstalled => Tools.HasAdb && Tools.HasEmulator;

    /// <summary>
    /// Raised after any mutation that other surfaces care about — an SDK package installed, an
    /// environment variable written, an AVD created — so state-driven pages (Home's checks) can refresh
    /// without polling. A lightweight in-process signal, not a filesystem watch.
    /// </summary>
    public event Action? StateChanged;

    /// <summary>Announce that the machine's Android state changed.</summary>
    public void NotifyStateChanged() => StateChanged?.Invoke();

    /// <summary>Run a blocking Core call on a background thread (keeps the UI responsive).</summary>
    public static Task<T> RunAsync<T>(Func<T> work) => Task.Run(work);

    public static Task RunAsync(Action work) => Task.Run(work);

    /// <summary>
    /// The Windows environment editor, or a read-only stub elsewhere. Emuwren is Windows-only, but Core
    /// stays OS-agnostic and the tests run wherever, so this must not throw off-Windows.
    /// </summary>
    static IEnvironmentEditor DefaultEnvironmentEditor()
        => OperatingSystem.IsWindows()
            ? new WindowsEnvironmentEditor(new WindowsElevationRunner())
            : new UnsupportedEnvironmentEditor();
}

/// <summary>
/// Stands in for the environment editor on platforms Emuwren doesn't support. Reads come back empty and
/// writes throw, so a non-Windows run degrades to "can't see or change your environment" rather than
/// silently pretending to have done something.
/// </summary>
sealed class UnsupportedEnvironmentEditor : IEnvironmentEditor
{
    public string? GetUserVariable(string name) => null;
    public string? GetMachineVariable(string name) => null;
    public string? ReadRawUserPath() => null;
    public string? ReadRawMachinePath() => null;

    public void SetUserVariable(string name, string? value) => throw Unsupported();
    public void WriteRawUserPath(string value) => throw Unsupported();

    public ElevationResult SetMachineVariable(string name, string? value)
        => new(ElevationOutcome.Failed, -1, Unsupported().Message);

    static PlatformNotSupportedException Unsupported()
        => new("Emuwren can only change environment variables on Windows.");
}
