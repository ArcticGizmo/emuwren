using Emuwren.Core.Env;
using Emuwren.Core.Processes;
using Emuwren.Core.Settings;

namespace Emuwren.Core.Cli;

/// <summary>Thrown when an Android CLI call was asked for but no executable could be found.</summary>
public sealed class AndroidCliMissingException()
    : Exception("The Android CLI isn't installed, or Emuwren can't find it. Install it from Home.");

/// <summary>
/// The single door every Android CLI call goes through. It resolves the executable, applies the global
/// options (<c>--sdk</c>), runs the process, and strips the tool's habitual stderr noise
/// (<see cref="CliNoise"/>) so callers only see real diagnostics.
/// </summary>
/// <remarks>
/// Global options must precede the subcommand (<c>android --sdk=… sdk list</c>) — the CLI's own usage
/// line says so, and passing <c>--sdk</c> after the subcommand is rejected as an unknown option. Channel
/// flags (<c>--beta</c>/<c>--canary</c>) are the opposite: they belong to the subcommand, so callers add
/// those themselves.
/// </remarks>
/// <param name="searchContext">Supplies where to look, evaluated afresh on every discovery. The App
/// passes a factory that re-reads the user <c>PATH</c> from the registry, so a just-installed CLI is
/// found without restarting Emuwren; tests pass a fixed context so discovery can't wander off into the
/// real machine's environment.</param>
/// <param name="androidHome">The current effective <c>ANDROID_HOME</c>, read afresh on every call. The CLI
/// resolves its SDK from <c>ANDROID_HOME</c>, but a child inherits Emuwren's environment block, which is
/// frozen at launch — so a value set or cleared since then (by Home's own fix, by Teardown, or by hand) would
/// send packages to one folder while Home probes another, and the install step could never tick. Null
/// leaves the inherited block alone, which is what tests want.</param>
public sealed class AndroidCliRunner(
    IProcessRunner runner,
    AndroidCliLocator locator,
    ISettingsStore settings,
    Func<CliSearchContext> searchContext,
    Func<string?>? androidHome = null)
{
    AndroidCliLocation _location = AndroidCliLocation.Missing;

    /// <summary>The last known location. Call <see cref="Relocate"/> to refresh it.</summary>
    public AndroidCliLocation Location => _location;

    /// <summary>
    /// Whether the CLI has been launched at least once this session. The first launch pays the cold start —
    /// <c>android.exe</c> is a launcher that spins up a bundled JRE and loads a ~50 MB jar (§1.7), tens of
    /// seconds off a cold disk cache — while later launches don't. Drives the SDK page's "Starting the
    /// Android CLI…" hint, and is why warming the CLI at startup (<see cref="AndroidCliService.Warm"/>) is
    /// worth doing.
    /// </summary>
    public bool HasLaunched { get; private set; }

    /// <summary>Re-run discovery and return what was found. Cheap; safe to call whenever state may have changed.</summary>
    public AndroidCliLocation Relocate() => _location = locator.Locate(searchContext());

    /// <summary>Discovery result, running it once if it hasn't been run yet.</summary>
    public AndroidCliLocation EnsureLocated()
        => _location.Found ? _location : Relocate();

    /// <summary>
    /// Run the CLI with <paramref name="arguments"/> (the subcommand and its flags — global options are
    /// added here).
    /// </summary>
    /// <param name="onOutput">Streams each line as it arrives, for long operations. Noise is filtered
    /// out of the stream too, so a progress view never shows it.</param>
    /// <exception cref="AndroidCliMissingException">No executable could be found.</exception>
    public CliOutput Run(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default,
        Action<string>? onOutput = null)
    {
        var location = EnsureLocated();
        if (location.ExecutablePath is not { } exe) throw new AndroidCliMissingException();

        // The bundled JRE is about to spin up; from here on this session's launches are warm.
        HasLaunched = true;

        var result = runner.Run(
            exe,
            [.. GlobalOptions(), .. arguments],
            workingDirectory: null,
            cancellationToken,
            onOutput is null ? null : line => { if (!CliNoise.IsNoise(line)) onOutput(line); },
            ChildEnvironment());

        return new CliOutput(
            CliNoise.Strip(result.OutLines),
            CliNoise.Strip(result.ErrLines),
            result.ExitCode);
    }

    /// <summary>
    /// The call as it would be typed, e.g. <c>android emulator create medium_phone</c>.
    /// </summary>
    /// <remarks>
    /// For echoing into a progress view above the output it produced. The CLI does not print what it was
    /// asked to do, so without this a user watching a long operation sees output with no idea which
    /// command produced it — and no way to reproduce it in a terminal. The executable is shown by file
    /// name rather than in full: the path is sixty characters of winget hash and says nothing useful.
    /// Global options are included because they change the behaviour and are otherwise invisible.
    /// </remarks>
    public string CommandLine(IReadOnlyList<string> arguments)
    {
        var exe = _location.ExecutablePath is { Length: > 0 } path
            ? Path.GetFileNameWithoutExtension(path)
            : "android";

        return string.Join(' ', new[] { exe }.Concat(GlobalOptions()).Concat(arguments).Select(Quote));
    }

    /// <summary>Wrap an argument in quotes when it contains a space, so the line can be pasted and run.</summary>
    static string Quote(string argument)
        => argument.Contains(' ') ? $"\"{argument}\"" : argument;

    /// <summary>
    /// Global options for every call. Currently only the SDK path override, and only when the user has
    /// actually set one — otherwise the CLI's own resolution (which honours <c>ANDROID_HOME</c>) is left
    /// alone, since that's the thing Emuwren's Home page is helping them get right.
    /// </summary>
    IReadOnlyList<string> GlobalOptions()
        => settings.Get().SdkPathOverride is { Length: > 0 } sdk ? [$"--sdk={sdk}"] : [];

    /// <summary>
    /// What the CLI will resolve its SDK from on the next call: the override when there is one, otherwise
    /// <c>ANDROID_HOME</c>, otherwise nothing (the CLI's built-in default). Anything remembered from an
    /// earlier call — the SDK path <c>android info</c> reported — is only valid while this hasn't changed.
    /// </summary>
    public string SdkSource()
    {
        if (settings.Get().SdkPathOverride is { Length: > 0 } sdk) return $"--sdk={sdk}";
        if (androidHome is null) return "";
        return androidHome() is { Length: > 0 } home ? $"{EnvironmentService.AndroidHomeVar}={home}" : "";
    }

    /// <summary>An empty value removes the variable from the child (see <see cref="IProcessRunner"/>).</summary>
    IReadOnlyDictionary<string, string>? ChildEnvironment()
        => androidHome is null
            ? null
            : new Dictionary<string, string> { [EnvironmentService.AndroidHomeVar] = androidHome() ?? "" };
}
