using Emuwren.Core.Emulator;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Sdk;

/// <summary>
/// Whether a package's files are held open by something that's running, checked <i>before</i> handing the
/// job to the Android CLI.
/// </summary>
/// <remarks>
/// <para>
/// The CLI installs a package by deleting its directory and unzipping the new copy in its place
/// (<c>LocalSdk.install</c> → <c>deleteRecursively</c>). Windows won't delete a running executable, so
/// updating <c>platform-tools</c> while the adb server is up doesn't fail politely: the CLI throws
/// <c>java.nio.file.AccessDeniedException</c> out of <c>Files.delete</c>, writes a crash report under
/// <c>.android/cli/analytics/crash_reports</c>, and prints nothing a user can act on. Observed on the
/// development machine updating <c>platform-tools</c> with adb running.
/// </para>
/// <para>
/// This is the same hazard teardown already guards (<see cref="AdbServerGuard.HoldersOf"/>), reached by a
/// different route — an update is a delete too. Checking here means the user is told which process to close
/// instead of being handed a Java stack trace about a path they never chose.
/// </para>
/// <para>
/// Best-effort, and knowingly so: it finds a process by where its image lives, which catches adb and the
/// emulator running out of the SDK. Something holding SDK files from elsewhere (Android Studio) is invisible
/// to it, and the CLI's own crash remains the backstop for that.
/// </para>
/// </remarks>
/// <param name="cliSdkPath">Where the CLI says it keeps the SDK, asked only when nothing else knows.
/// See <see cref="Root"/> — without this the check quietly does nothing on the exact machines it's for.</param>
public sealed class SdkPackageLocks(AdbServerGuard adbServer, SdkTools tools, Func<string?>? cliSdkPath = null)
{
    string? _resolvedCliSdkPath;
    bool _askedCli;

    /// <summary>
    /// The SDK root to check inside.
    /// </summary>
    /// <remarks>
    /// <see cref="SdkTools.SdkRoot"/> covers the settings override and <c>ANDROID_HOME</c>, but the CLI
    /// needs neither — with both unset it installs to its own default and works fine. That is not a corner
    /// case: it is the state of a machine that has just installed the CLI and not yet run Home's fix, which
    /// is precisely when someone updates <c>platform-tools</c> and hits the crash. Falling back to the
    /// CLI's own answer is what makes the guard apply there.
    ///
    /// The fallback costs an <c>android info</c>, so it's asked once and remembered. The configured root
    /// still wins whenever there is one, so a later <c>ANDROID_HOME</c> takes effect immediately.
    /// </remarks>
    public string? Root
    {
        get
        {
            if (tools.SdkRoot is { Length: > 0 } configured) return configured;
            if (cliSdkPath is null) return null;

            if (!_askedCli)
            {
                _askedCli = true;
                try { _resolvedCliSdkPath = cliSdkPath(); }
                catch { _resolvedCliSdkPath = null; }
            }

            return _resolvedCliSdkPath is { Length: > 0 } fromCli ? fromCli : null;
        }
    }

    /// <summary>
    /// Where the CLI keeps <paramref name="packagePath"/> on disk, or null when the SDK root is unknown.
    /// The package id <i>is</i> the relative directory — <c>build-tools/35.0.0</c> unzips to
    /// <c>&lt;sdk&gt;\build-tools\35.0.0</c> — so this is a path join, not a lookup.
    /// </summary>
    public string? DirectoryOf(string packagePath)
    {
        if (Root is not { Length: > 0 } root) return null;
        if (string.IsNullOrWhiteSpace(packagePath)) return null;

        var relative = packagePath.Replace('/', Path.DirectorySeparatorChar).Trim();
        return Path.Combine(root, relative);
    }

    /// <summary>Processes running out of <paramref name="packagePath"/>'s directory.</summary>
    public IReadOnlyList<RunningProcess> HoldersOf(string packagePath)
        => DirectoryOf(packagePath) is { } directory ? adbServer.HoldersOf([directory]) : [];

    /// <summary>
    /// Why <paramref name="packagePath"/> can't be replaced right now, as a sentence naming the process and
    /// what to do about it — or null when nothing is in the way.
    /// </summary>
    public string? Blocker(string packagePath)
    {
        var holders = HoldersOf(packagePath);
        if (holders.Count == 0) return null;

        var who = string.Join(", ", holders.Select(h => h.Describe));
        var verb = holders.Count == 1 ? "is" : "are";

        // Name the remedy, not just the obstacle. Every process this can see is one Emuwren can stop.
        var remedy = holders.All(h => string.Equals(h.Name, AdbServerGuard.ProcessName, StringComparison.OrdinalIgnoreCase))
            ? "Stop the adb server on the Emulators page and try again."
            : "Close it and try again.";

        return $"{who} {verb} running from this package's folder, so the CLI can't replace it. {remedy}";
    }

    /// <summary>
    /// The same check for an operation that rewrites whatever it likes across the SDK — <c>sdk update</c>
    /// with no package named, which updates everything installed.
    /// </summary>
    public string? BlockerForWholeSdk()
    {
        if (Root is not { Length: > 0 } root) return null;

        var holders = adbServer.HoldersOf([root]);
        if (holders.Count == 0) return null;

        var who = string.Join(", ", holders.Select(h => h.Describe));
        var verb = holders.Count == 1 ? "is" : "are";
        return $"{who} {verb} running from inside the SDK, so an update that touches those files will fail. " +
               "Stop the adb server on the Emulators page, close any running emulator, and try again.";
    }
}
