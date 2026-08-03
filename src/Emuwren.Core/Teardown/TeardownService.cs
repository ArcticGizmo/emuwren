using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;
using Emuwren.Core.Sdk;

namespace Emuwren.Core.Teardown;

/// <summary>
/// Undoes what setup did, so both directions can be tested by hand.
///
/// <para>
/// <b>Read the teardown section of CLAUDE.md before touching this.</b> Every method below destroys state on
/// the developer's own machine that this repo cannot restore — real registry values, the real installed CLI,
/// and real emulator disk images. It must only ever run from a deliberate user click in the Teardown page,
/// never from a test, a script, the headless renderer, or a CLI verb. There is deliberately no
/// <c>emuwren teardown</c> command, and none may be added.
/// </para>
///
/// <para>
/// What it honestly <i>cannot</i> do: clear a machine-scope variable, or remove a machine-wide <c>PATH</c>
/// entry. Both need elevation, which Emuwren never asks for. Where that applies, the outcome says so rather
/// than reporting a success that didn't happen — a teardown that silently leaves the thing behind is worse
/// than one that refuses, because the next setup test starts from a state you think you cleared.
/// </para>
/// </summary>
/// <param name="paths">The real directories teardown deletes. <b>Injected, not read from the
/// environment</b>, so a test can never be pointed at the developer's actual <c>%USERPROFILE%\.android</c> or
/// <c>%LOCALAPPDATA%\Android</c> — this service deletes them recursively, and a default that resolved to a
/// real path would make one careless test destructive.</param>
public sealed class TeardownService(
    IEnvironmentEditor editor,
    EnvironmentService environment,
    AndroidCliService cli,
    AndroidCliLocator locator,
    AvdStore avds,
    AdbService adb,
    IProcessRunner runner,
    IFileProbe probe,
    Func<CliSearchContext> searchContext,
    TeardownPaths paths,
    AdbServerGuard adbServer,
    SdkCatalogCache sdkCache,
    CliInfoCache cliInfoCache)
{
    /// <summary>The phrase the user types to confirm. Deliberately not a yes/no.</summary>
    public const string ConfirmationPhrase = "TEARDOWN";

    /// <summary>
    /// The order actions run in, regardless of the order they were selected. This is the reverse of setup:
    /// AVDs go first (while adb and the CLI still exist to check them), the environment next, and the CLI
    /// itself last — uninstalling it first would leave the earlier steps unable to inspect anything.
    /// </summary>
    static readonly TeardownAction[] Order =
    [
        // First: a live emulator holds its AVD's disk images (pstore.bin and the rest) and the SDK's own
        // qemu binaries open, so it must be gone before either the AVDs or the SDK can be deleted. It needs
        // no adb — it's a straight process terminate — so it runs even ahead of stopping the server.
        TeardownAction.StopEmulators,
        // Then the adb server. adb runs out of platform-tools, so every delete below this line fails on
        // locked files while the server is up.
        TeardownAction.StopAdbServer,
        TeardownAction.DeleteAllAvds,
        TeardownAction.RemovePathEntry,
        TeardownAction.ClearAndroidHome,
        TeardownAction.ClearMachineAndroidHome,
        TeardownAction.ClearLegacySdkRoot,
        // The SDK goes before the CLI: while the CLI is still installed, its own reported SDK path is
        // available as a cross-check on what's about to be deleted.
        TeardownAction.DeleteSdkDirectory,
        TeardownAction.UninstallCli,
        TeardownAction.DeleteCliData,
    ];

    /// <summary>
    /// Look at the machine and describe what each action would do. Read-only — this is the method the page
    /// calls on every visit, and it must never change anything.
    /// </summary>
    public IReadOnlyList<TeardownItem> Inspect(CancellationToken cancellationToken = default)
    {
        var env = environment.Read();
        var location = cli.Locate();

        return
        [
            InspectStopEmulators(),
            InspectAdbServer(),
            InspectAvds(cancellationToken),
            InspectPathEntry(env),
            InspectAndroidHome(env),
            InspectMachineAndroidHome(),
            InspectLegacyRoot(),
            InspectSdkDirectory(env),
            InspectCli(location),
            InspectCliData(),
        ];
    }

    /// <summary>Checklist rows for the selected actions, in execution order.</summary>
    public IReadOnlyList<OperationStep> Plan(IReadOnlyCollection<TeardownAction> actions)
        => Order.Where(actions.Contains).Select(a => new OperationStep(a.ToString(), Label(a))).ToArray();

    /// <summary>
    /// Run the selected actions, in <see cref="Order"/>.
    /// </summary>
    /// <param name="confirmation">Must equal <see cref="ConfirmationPhrase"/>. A guard against a
    /// mis-wired command reaching this by accident, not a substitute for the UI's own confirmation.</param>
    /// <exception cref="ArgumentException">The confirmation phrase is wrong.</exception>
    public IReadOnlyList<TeardownOutcome> Execute(
        IReadOnlyCollection<TeardownAction> actions,
        string confirmation,
        IProgress<OperationStepProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (confirmation != ConfirmationPhrase)
            throw new ArgumentException($"Teardown needs the confirmation phrase “{ConfirmationPhrase}”.");

        var outcomes = new List<TeardownOutcome>();

        foreach (var action in Order.Where(actions.Contains))
        {
            var id = action.ToString();
            Report(progress, id, OperationStepState.Running);
            try
            {
                var outcome = Run(action, line => Stream(progress, id, line), cancellationToken);
                outcomes.Add(outcome);
                Report(progress, id,
                    outcome.Succeeded ? OperationStepState.Done : OperationStepState.Warning,
                    outcome.Message);
            }
            catch (OperationCanceledException)
            {
                Report(progress, id, OperationStepState.Warning, "cancelled");
                throw;
            }
            catch (Exception ex)
            {
                outcomes.Add(new TeardownOutcome(action, false, ex.Message));
                Report(progress, id, OperationStepState.Error, ex.Message);
            }
        }

        // Teardown resets the machine, so the app's cached picture of it is now a lie: the SDK catalogue cache
        // isn't keyed to the SDK existing, so the SDK page would keep listing packages as "installed" that
        // this run just deleted, and the cached `android info` would still name a CLI that's gone. Drop both —
        // they're convenience caches that rebuild on the next fetch — so the next page load reads reality.
        // This is the same "don't leave a half-cleared state that lies to the next test" rule the deletes
        // follow, applied to the app's own store rather than the machine's.
        sdkCache.Clear();
        cliInfoCache.Clear();

        return outcomes;
    }

    TeardownOutcome Run(TeardownAction action, Action<string> onOutput, CancellationToken token) => action switch
    {
        TeardownAction.StopEmulators => StopEmulators(onOutput),
        TeardownAction.StopAdbServer => StopAdbServer(onOutput, token),
        TeardownAction.DeleteAllAvds => DeleteAllAvds(token),
        TeardownAction.RemovePathEntry => RemovePathEntry(),
        TeardownAction.ClearAndroidHome => ClearVariable(
            EnvironmentService.AndroidHomeVar, TeardownAction.ClearAndroidHome),
        TeardownAction.ClearMachineAndroidHome => ClearMachineAndroidHome(),
        TeardownAction.ClearLegacySdkRoot => ClearVariable(
            EnvironmentService.LegacySdkRootVar, TeardownAction.ClearLegacySdkRoot),
        TeardownAction.DeleteSdkDirectory => DeleteSdkDirectory(environment.Read()),
        TeardownAction.UninstallCli => UninstallCli(onOutput, token),
        TeardownAction.DeleteCliData => DeleteCliData(),
        _ => new TeardownOutcome(action, false, "Not implemented."),
    };

    // --- The machine-wide ANDROID_HOME (needs admin) ---

    TeardownItem InspectMachineAndroidHome()
    {
        const string title = "Clear ANDROID_HOME for everyone";

        if (editor.GetMachineVariable(EnvironmentService.AndroidHomeVar) is not { Length: > 0 } machine)
            return new TeardownItem(TeardownAction.ClearMachineAndroidHome, title,
                "Not set machine-wide.", false);

        return new TeardownItem(TeardownAction.ClearMachineAndroidHome, title,
            $"Currently “{machine}”, set for every user on this machine — typically by an Android Studio " +
            "install. Clearing it needs administrator rights, so Windows will ask.", true);
    }

    TeardownOutcome ClearMachineAndroidHome()
    {
        var previous = editor.GetMachineVariable(EnvironmentService.AndroidHomeVar);
        if (previous is not { Length: > 0 })
            return new TeardownOutcome(TeardownAction.ClearMachineAndroidHome, true,
                "ANDROID_HOME wasn't set machine-wide.");

        var result = environment.ClearMachineAndroidHome();

        return result.Outcome switch
        {
            // Declining UAC is a decision, not a fault — report it plainly and don't dress it up as an error.
            ElevationOutcome.Declined => new TeardownOutcome(TeardownAction.ClearMachineAndroidHome, false,
                "You dismissed the administrator prompt, so the machine-wide ANDROID_HOME is unchanged."),

            ElevationOutcome.Failed => new TeardownOutcome(TeardownAction.ClearMachineAndroidHome, false,
                result.Error ?? "Couldn't clear the machine-wide ANDROID_HOME."),

            _ when result.ExitCode != 0 => new TeardownOutcome(TeardownAction.ClearMachineAndroidHome, false,
                $"The elevated command exited {result.ExitCode}; ANDROID_HOME may still be set machine-wide."),

            _ => new TeardownOutcome(TeardownAction.ClearMachineAndroidHome, true,
                $"Cleared the machine-wide ANDROID_HOME (was “{previous}”)."),
        };
    }

    // --- The adb server ---

    TeardownItem InspectAdbServer()
    {
        const string title = "Stop the adb server";

        var status = adbServer.Status();
        if (!status.Running)
            return new TeardownItem(TeardownAction.StopAdbServer, title, "Not running.", false);

        var from = status.Paths.Count > 0 ? $" running from {string.Join(", ", status.Paths)}" : "";
        return new TeardownItem(TeardownAction.StopAdbServer, title,
            $"{status.Describe}{from}. It holds platform-tools open, so the deletes below will fail on " +
            "locked files until it's stopped. Nothing is lost by stopping it — the next adb command starts " +
            "it again.", true);
    }

    TeardownOutcome StopAdbServer(Action<string> onOutput, CancellationToken token)
    {
        var result = adbServer.Stop(onOutput, token);
        return new TeardownOutcome(TeardownAction.StopAdbServer, result.Stopped, result.Message);
    }

    // --- Running emulators ---

    TeardownItem InspectStopEmulators()
    {
        const string title = "Stop running emulators";

        var running = adbServer.RunningEmulators();
        if (running.Count == 0)
            return new TeardownItem(TeardownAction.StopEmulators, title, "None are running.", false);

        var names = string.Join(", ", running.Select(p => p.Describe));
        var one = running.Count == 1;
        return new TeardownItem(TeardownAction.StopEmulators, title,
            $"{names} {(one ? "is" : "are")} running from the SDK, holding the disk images open. " +
            $"{(one ? "It" : "They")} will be stopped forcibly — any unsaved state in the running " +
            $"device{(one ? "" : "s")} is lost — which is what frees the images so the devices and the SDK " +
            "can be deleted.", true);
    }

    TeardownOutcome StopEmulators(Action<string> onOutput)
    {
        var result = adbServer.StopEmulators(onOutput);
        return new TeardownOutcome(TeardownAction.StopEmulators, result.Stopped, result.Message);
    }

    /// <summary>A cap on how many files a single AVD contributes to the reverse lookup. AVDs hold a few dozen
    /// files; this only guards against a pathological snapshot tree turning a read-only check into a crawl.</summary>
    const int MaxFilesPerAvd = 256;

    /// <summary>
    /// The reverse lookup behind the "what's locking my devices?" list: every process holding a handle to a
    /// file under any AVD's directory, whatever that process is. <b>Read-only</b> — it starts no adb server
    /// and no emulator, it only asks the OS who already has these files open, so it's safe to call on every
    /// visit to the page. Empty when nothing is locked, which is the normal case.
    /// </summary>
    public IReadOnlyList<RunningProcess> AvdFileHolders()
    {
        var files = avds.List()
            .SelectMany(a => SafeFilesUnder(a.Directory))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return files.Length == 0 ? [] : adbServer.HoldersOfFiles(files);
    }

    /// <summary>
    /// End one holding process by id — the manual "Kill" the user clicks against an entry in the locked-files
    /// list. Deliberately per-process and user-driven: the reverse lookup can turn up the user's IDE or an
    /// antivirus, and it is not this app's place to force-end those without a click. Only ever reachable from
    /// that click; like everything here it must never be driven from a test against a real process.
    /// </summary>
    /// <returns>Whether the process is gone.</returns>
    public bool KillHolder(int id) => adbServer.Terminate(id);

    static IReadOnlyList<string> SafeFilesUnder(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return [];
            return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Take(MaxFilesPerAvd).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Processes that would make deleting <paramref name="targets"/> fail, as a sentence — or null when
    /// there's nothing in the way.
    /// </summary>
    /// <remarks>
    /// Checked before each delete rather than relying on the delete's own error, so the user is told
    /// <i>what</i> to close instead of being handed a locked-file message about a path they didn't choose.
    /// </remarks>
    string? Blockers(IEnumerable<string> targets)
    {
        var holders = adbServer.HoldersOf(targets);
        if (holders.Count == 0) return null;

        return string.Join(", ", holders.Select(h => h.Describe)) +
               (holders.Count == 1 ? " is running from there" : " are running from there");
    }

    // --- Environment ---

    TeardownItem InspectAndroidHome(EnvironmentReport env)
    {
        const string title = "Clear ANDROID_HOME for you";

        var user = editor.GetUserVariable(EnvironmentService.AndroidHomeVar);
        if (user is { Length: > 0 })
            return new TeardownItem(TeardownAction.ClearAndroidHome, title,
                $"Currently “{user}”, set for your user." +
                (env.AndroidHomeIsMachineWide
                    // Shadowing: clearing the user copy reveals the machine one rather than unsetting it.
                    ? " Clearing it will fall back to the machine-wide value, not to nothing."
                    : " Every Android tool will stop finding the SDK."),
                true);

        return new TeardownItem(TeardownAction.ClearAndroidHome, title,
            env.AndroidHomeIsMachineWide
                ? "Not set for your user — it comes from the machine-wide value. Use the row below."
                : "Already unset.",
            false);
    }

    TeardownItem InspectLegacyRoot()
    {
        var user = editor.GetUserVariable(EnvironmentService.LegacySdkRootVar);
        if (user is { Length: > 0 })
            return new TeardownItem(TeardownAction.ClearLegacySdkRoot, "Clear ANDROID_SDK_ROOT",
                $"Currently “{user}”, set for your user.", true);

        if (editor.GetMachineVariable(EnvironmentService.LegacySdkRootVar) is { Length: > 0 } machine)
            return new TeardownItem(TeardownAction.ClearLegacySdkRoot, "Clear ANDROID_SDK_ROOT",
                $"Set to “{machine}” for the whole machine, which needs admin rights to change.", false,
                Blocker: "machine-wide — needs admin");

        return new TeardownItem(TeardownAction.ClearLegacySdkRoot, "Clear ANDROID_SDK_ROOT",
            "Already unset.", false);
    }

    TeardownItem InspectPathEntry(EnvironmentReport env)
    {
        if (!env.PathReadable)
            return new TeardownItem(TeardownAction.RemovePathEntry, "Remove platform-tools from PATH",
                "Emuwren couldn't read your PATH from the registry, so it won't change it.", false,
                Blocker: "PATH unreadable");

        if (env.PlatformToolsScope == VariableScope.User)
            return new TeardownItem(TeardownAction.RemovePathEntry, "Remove platform-tools from PATH",
                "On your user PATH. adb will stop working from a terminal.", true);

        if (env.PlatformToolsIsMachineWide)
            return new TeardownItem(TeardownAction.RemovePathEntry, "Remove platform-tools from PATH",
                "On the machine-wide PATH, which needs admin rights to change. Emuwren can't remove it.",
                false, Blocker: "machine-wide — needs admin");

        return new TeardownItem(TeardownAction.RemovePathEntry, "Remove platform-tools from PATH",
            "Not on your PATH.", false);
    }

    TeardownOutcome ClearVariable(string name, TeardownAction action)
    {
        if (editor.GetUserVariable(name) is not { Length: > 0 } previous)
        {
            // Report the machine-scope survivor rather than a bare success, so the next setup test isn't
            // started from a state the user believes is clean.
            return editor.GetMachineVariable(name) is { Length: > 0 } machine
                ? new TeardownOutcome(action, false,
                    $"{name} wasn't set for your user. It's still set machine-wide to “{machine}”, which needs admin rights to clear.")
                : new TeardownOutcome(action, true, $"{name} was already unset.");
        }

        editor.SetUserVariable(name, null);

        var survivor = editor.GetMachineVariable(name);
        return survivor is { Length: > 0 }
            ? new TeardownOutcome(action, true,
                $"Cleared your {name} (was “{previous}”). Note the machine-wide value “{survivor}” is still there.")
            : new TeardownOutcome(action, true, $"Cleared {name} (was “{previous}”).");
    }

    TeardownOutcome RemovePathEntry()
    {
        var change = environment.RemovePlatformToolsFromPath();
        return new TeardownOutcome(TeardownAction.RemovePathEntry, true,
            change.Changes
                ? "Removed platform-tools from your user PATH. Open a new terminal to see it."
                : "platform-tools wasn't on your user PATH.");
    }

    // --- The CLI ---

    TeardownItem InspectCli(AndroidCliLocation location)
    {
        if (!location.Found)
            return new TeardownItem(TeardownAction.UninstallCli, "Uninstall the Android CLI",
                "Not installed.", false);

        if (FindWinget() is null)
            return new TeardownItem(TeardownAction.UninstallCli, "Uninstall the Android CLI",
                $"Installed at {location.ExecutablePath}, but winget isn't available to remove it. " +
                "Delete it by hand.", false, Blocker: "winget not available");

        return new TeardownItem(TeardownAction.UninstallCli, "Uninstall the Android CLI",
            $"Installed at {location.ExecutablePath}. Nothing in Emuwren will work afterwards until you reinstall it.",
            true);
    }

    TeardownOutcome UninstallCli(Action<string> onOutput, CancellationToken token)
    {
        if (FindWinget() is not { } winget)
            return new TeardownOutcome(TeardownAction.UninstallCli, false,
                "winget isn't available, so Emuwren can't uninstall the CLI. Remove it by hand.");

        var result = runner.Run(winget,
            [
                "uninstall", "--id", AndroidCliLocator.WingetPackageId, "--exact",
                "--accept-source-agreements", "--disable-interactivity",
            ],
            workingDirectory: null, token, onOutput);

        // Verified by re-running discovery, not by winget's exit code — the same rule the installer uses.
        var stillThere = locator.Locate(searchContext());
        if (stillThere.Found)
            return new TeardownOutcome(TeardownAction.UninstallCli, false,
                $"winget exited {result.ExitCode}, but android.exe is still at {stillThere.ExecutablePath}.");

        return new TeardownOutcome(TeardownAction.UninstallCli, true, "Uninstalled the Android CLI.");
    }

    TeardownItem InspectCliData()
    {
        // Real Directory.Exists throughout, deliberately — the same source the delete goes through. Probing
        // these via IFileProbe let inspection and deletion disagree about what was on disk.
        var found = DiskFootprint.MeasureAll(paths.CliDataCandidates);
        if (found.Count == 0)
            return new TeardownItem(TeardownAction.DeleteCliData, "Delete the CLI's data",
                "Nothing there.", false);

        var preserved = string.Join(" and ", TeardownPaths.Preserved.Select(p => p.Name));
        return new TeardownItem(TeardownAction.DeleteCliData, "Delete the CLI's data",
            $"Deletes {string.Join(", ", found.Select(f => f.Describe))} — the CLI's payload and its cached " +
            $"repository index. Leaves {preserved} alone. Removing this makes a reinstall a genuinely fresh one.",
            true);
    }

    TeardownOutcome DeleteCliData()
    {
        var found = DiskFootprint.MeasureAll(paths.CliDataCandidates);
        if (found.Count == 0)
            return new TeardownOutcome(TeardownAction.DeleteCliData, true, "The CLI had no data directories.");

        // The CLI's own launcher lives in .android\bin, so a running `android` command blocks this too.
        if (Blockers(found.Select(f => f.Path)) is { } blocked)
            return new TeardownOutcome(TeardownAction.DeleteCliData, false,
                $"Didn't delete the CLI's data — {blocked}. Wait for it to finish and try again.");

        var (deleted, failed) = DeleteAll(found.Select(f => f.Path));

        return failed.Count == 0
            ? new TeardownOutcome(TeardownAction.DeleteCliData, true,
                $"Deleted {string.Join(", ", deleted)}.")
            : new TeardownOutcome(TeardownAction.DeleteCliData, false,
                $"Deleted {deleted.Count} of {found.Count}; {failed.First().Key} failed: {failed.First().Value}");
    }

    // --- The SDK itself ---

    /// <summary>
    /// The directories that make up the SDK: <c>%LOCALAPPDATA%\Android</c>, plus the resolved SDK root when
    /// that lives somewhere else. The wrapper directory is included rather than just <c>…\Android\Sdk</c>,
    /// because leaving an empty <c>Android</c> folder behind isn't a teardown.
    /// </summary>
    IReadOnlyList<string> SdkTargets(EnvironmentReport env)
    {
        var targets = new List<string> { paths.LocalAppDataAndroid };

        // A custom SDK location outside AppData has to be named explicitly or it would silently survive.
        if (env.AndroidHome is { Length: > 0 } home && !IsUnder(home, paths.LocalAppDataAndroid))
            targets.Add(home.TrimEnd('\\', '/'));

        return targets;
    }

    TeardownItem InspectSdkDirectory(EnvironmentReport env)
    {
        var found = DiskFootprint.MeasureAll(SdkTargets(env));
        if (found.Count == 0)
            return new TeardownItem(TeardownAction.DeleteSdkDirectory, "Delete the SDK",
                "Nothing there.", false, Irreversible: true);

        var total = new DiskFootprint("", found.Sum(f => f.Bytes));
        var detail = $"Deletes {string.Join(", ", found.Select(f => f.Describe))} — {total.SizeText} in total, " +
            "every platform, build-tool and system image you've downloaded. Getting it back means " +
            "downloading it all again.";

        // Something is running out of the SDK — adb, or a running emulator. Holder detection only ever finds
        // those (it can't see an IDE holding a handle from elsewhere), and both are cleared by a stop-action
        // that teardown runs first. So this stays *selectable* rather than refusing: ticking it force-ticks
        // the stop it needs (see TeardownDependencies), and the run-time re-check in DeleteSdkDirectory is the
        // backstop if that somehow doesn't happen. Refusing here just left the user unable to choose it.
        if (Blockers(found.Select(f => f.Path)) is { } blocked)
            return new TeardownItem(TeardownAction.DeleteSdkDirectory, "Delete the SDK",
                $"{detail} Currently {blocked} — ticking this stops it first, then deletes.",
                true, Irreversible: true);

        return new TeardownItem(TeardownAction.DeleteSdkDirectory, "Delete the SDK", detail,
            true, Irreversible: true);
    }

    TeardownOutcome DeleteSdkDirectory(EnvironmentReport env)
    {
        var found = DiskFootprint.MeasureAll(SdkTargets(env));
        if (found.Count == 0)
            return new TeardownOutcome(TeardownAction.DeleteSdkDirectory, true, "There was no SDK directory.");

        // Re-checked at run time, not just at inspection: the two can be minutes apart, and anything the
        // user did in between (opening Android Studio, starting an emulator) would put a lock back.
        if (Blockers(found.Select(f => f.Path)) is { } blocked)
            return new TeardownOutcome(TeardownAction.DeleteSdkDirectory, false,
                $"Didn't delete the SDK — {blocked}. Stop it and try again.");

        var (deleted, failed) = DeleteAll(found.Select(f => f.Path));
        var freed = new DiskFootprint("", found.Where(f => deleted.Contains(f.Path)).Sum(f => f.Bytes));

        return failed.Count == 0
            ? new TeardownOutcome(TeardownAction.DeleteSdkDirectory, true,
                $"Deleted the SDK, freeing {freed.SizeText}.")
            : new TeardownOutcome(TeardownAction.DeleteSdkDirectory, false,
                $"Deleted {deleted.Count} of {found.Count}; {failed.First().Key} failed: {failed.First().Value}. " +
                "A running emulator or an open shell can hold these files.");
    }

    /// <summary>Is <paramref name="path"/> inside <paramref name="parent"/> (or the same directory)?</summary>
    static bool IsUnder(string path, string parent)
    {
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Delete each path, collecting what worked and what didn't rather than stopping at the first failure.</summary>
    static (List<string> Deleted, Dictionary<string, string> Failed) DeleteAll(IEnumerable<string> targets)
    {
        var deleted = new List<string>();
        var failed = new Dictionary<string, string>();

        foreach (var target in targets)
        {
            try
            {
                if (Directory.Exists(target)) DeleteDirectory(target);
                deleted.Add(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed[target] = ex.Message;
            }
        }

        return (deleted, failed);
    }

    /// <summary>winget's executable, or null. Searched rather than shelled out to, so absence is clean.</summary>
    string? FindWinget()
    {
        foreach (var dir in searchContext().PathDirectories)
        {
            var candidate = Path.Combine(dir, "winget.exe");
            if (probe.FileExists(candidate)) return candidate;
        }
        return null;
    }

    // --- AVDs ---

    TeardownItem InspectAvds(CancellationToken token)
    {
        var all = avds.List();
        if (all.Count == 0)
            return new TeardownItem(TeardownAction.DeleteAllAvds, "Delete every virtual device",
                "There aren't any.", false, Irreversible: true);

        // Refuse while one is up: deleting the files underneath a running emulator leaves a half-deleted
        // device and a process writing to files that no longer exist.
        var running = SafeRunningNames(token);
        if (running.Count > 0)
            return new TeardownItem(TeardownAction.DeleteAllAvds, "Delete every virtual device",
                $"{string.Join(", ", running)} {(running.Count == 1 ? "is" : "are")} running. Stop " +
                $"{(running.Count == 1 ? "it" : "them")} on the Emulators page first.",
                false, Blocker: "a device is running", Irreversible: true);

        // A running emulator process that adb can't see — because the adb server is down, or it's a device
        // from another SDK. It still has the disk images open.
        if (Blockers(all.Select(a => a.Directory)) is { } blocked)
            return new TeardownItem(TeardownAction.DeleteAllAvds, "Delete every virtual device",
                $"Can't delete them — {blocked}. Stop the emulator first.",
                false, Blocker: blocked, Irreversible: true);

        return new TeardownItem(TeardownAction.DeleteAllAvds, "Delete every virtual device",
            $"Deletes {all.Count} device{(all.Count == 1 ? "" : "s")} ({string.Join(", ", all.Select(a => a.Name))}) " +
            "from " + avds.Root + ", including their disk images and everything installed on them. " +
            "This cannot be undone by re-running setup.",
            true, Irreversible: true);
    }

    TeardownOutcome DeleteAllAvds(CancellationToken token)
    {
        var all = avds.List();
        if (all.Count == 0)
            return new TeardownOutcome(TeardownAction.DeleteAllAvds, true, "There were no virtual devices.");

        var running = SafeRunningNames(token);
        if (running.Count > 0)
            return new TeardownOutcome(TeardownAction.DeleteAllAvds, false,
                $"Didn't delete anything — {string.Join(", ", running)} still running.");

        var deleted = new List<string>();
        var failed = new Dictionary<string, string>();

        foreach (var avd in all)
        {
            try
            {
                // The AVD *is* these two filesystem entries, so removing them directly is the complete
                // operation — and it still works when the CLI has already been uninstalled.
                if (Directory.Exists(avd.Directory)) DeleteDirectory(avd.Directory);

                var pointer = avds.PointerPath(avd.Name);
                if (File.Exists(pointer)) { ClearReadOnly(pointer); File.Delete(pointer); }

                deleted.Add(avd.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed[avd.Name] = ex.Message;
            }
        }

        if (failed.Count == 0)
            return new TeardownOutcome(TeardownAction.DeleteAllAvds, true,
                $"Deleted {deleted.Count} virtual device{(deleted.Count == 1 ? "" : "s")}.");

        var first = failed.First();
        return new TeardownOutcome(TeardownAction.DeleteAllAvds, false,
            $"Deleted {deleted.Count} of {all.Count}; {first.Key} failed: {first.Value}");
    }

    /// <summary>
    /// AVD names with a live emulator, according to adb.
    /// </summary>
    /// <remarks>
    /// Passes <c>startServerIfStopped: false</c>, which is the whole point: <c>adb devices</c> starts the adb
    /// server, so asking this question the obvious way would leave an <c>adb.exe</c> running out of
    /// <c>platform-tools</c> and lock the SDK teardown is about to delete. If the server is down, nothing can
    /// be attached anyway — and a live emulator is caught separately by <see cref="Blockers"/>, which looks at
    /// processes rather than at adb.
    /// </remarks>
    IReadOnlyList<string> SafeRunningNames(CancellationToken token)
    {
        try
        {
            return adb.Devices(token, startServerIfStopped: false)
                .Where(d => d is { IsEmulator: true, AvdName: { Length: > 0 } })
                .Select(d => d.AvdName!)
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // adb missing or unhappy. Say nothing is running rather than blocking teardown forever — the
            // per-AVD delete below still fails safely if a file is genuinely locked by a live emulator.
            return [];
        }
    }

    /// <summary>
    /// Recursive delete with a short retry. Emulator directories hold large images that an antivirus or
    /// indexer may briefly hold open, and failing the whole teardown over a transient lock is unhelpful.
    /// </summary>
    /// <remarks>
    /// The read-only sweep is not optional. A file carrying the read-only attribute makes
    /// <see cref="Directory.Delete(string, bool)"/> throw <see cref="UnauthorizedAccessException"/> — "Access
    /// to the path is denied" — <i>even when nothing has it open and you own it</i>, and no amount of retrying
    /// clears it because it isn't a transient lock. Emulator data inherits read-only from the system-image
    /// files it's seeded from, and the SDK's own system images are read-only wholesale. The symptom that sent
    /// us here: a half-deleted AVD, everything gone except a read-only <c>pstore.bin</c>.
    /// </remarks>
    static void DeleteDirectory(string path)
    {
        const int attempts = 5;
        for (var i = 0; ; i++)
        {
            try
            {
                ClearReadOnlyTree(path);
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && i < attempts - 1)
            {
                Thread.Sleep(100 * (i + 1));
            }
        }
    }

    /// <summary>
    /// Drop the read-only attribute on a directory and everything under it, so a delete won't be refused on a
    /// read-only file. Best-effort per entry — one unreadable entry shouldn't abort the sweep, and the delete
    /// that follows still reports honestly if something is left behind.
    /// </summary>
    static void ClearReadOnlyTree(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            if (!dir.Exists) return;

            ClearReadOnly(dir);
            foreach (var entry in dir.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                ClearReadOnly(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            // A subdirectory vanished or couldn't be read mid-sweep. The delete's own retry still stands.
        }
    }

    /// <summary>Clear the read-only attribute on a single file, before deleting it directly.</summary>
    static void ClearReadOnly(string path)
    {
        var info = new FileInfo(path);
        if (info.Exists) ClearReadOnly(info);
    }

    static void ClearReadOnly(FileSystemInfo entry)
    {
        try
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                entry.Attributes &= ~FileAttributes.ReadOnly;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't reach this one — leave it; the delete will surface it if it's genuinely in the way.
        }
    }

    static string Label(TeardownAction action) => action switch
    {
        TeardownAction.StopEmulators => "Stop running emulators",
        TeardownAction.StopAdbServer => "Stop the adb server",
        TeardownAction.DeleteAllAvds => "Delete every virtual device",
        TeardownAction.RemovePathEntry => "Remove platform-tools from PATH",
        TeardownAction.ClearAndroidHome => "Clear ANDROID_HOME for you",
        TeardownAction.ClearMachineAndroidHome => "Clear ANDROID_HOME for everyone (needs admin)",
        TeardownAction.ClearLegacySdkRoot => "Clear ANDROID_SDK_ROOT",
        TeardownAction.DeleteSdkDirectory => "Delete the SDK",
        TeardownAction.UninstallCli => "Uninstall the Android CLI",
        TeardownAction.DeleteCliData => "Delete the CLI's data",
        _ => action.ToString(),
    };

    static void Report(IProgress<OperationStepProgress>? p, string id, OperationStepState state, string? detail = null)
        => p?.Report(new OperationStepProgress(id, state) { Detail = detail });

    static void Stream(IProgress<OperationStepProgress>? p, string id, string line)
        => p?.Report(new OperationStepProgress(id, OperationStepState.Running) { Output = line });
}
