using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;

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
/// <param name="cliDataDirectory">Where the CLI keeps its bundles. <b>Injected, not read from the
/// environment</b>, so a test can never be pointed at the developer's real
/// <c>%USERPROFILE%\.android\cli</c> — this service deletes it recursively, and a default that resolved to
/// the real path would make one careless test destructive.</param>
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
    Func<string> cliDataDirectory)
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
        TeardownAction.DeleteAllAvds,
        TeardownAction.RemovePathEntry,
        TeardownAction.ClearAndroidHome,
        TeardownAction.ClearLegacySdkRoot,
        TeardownAction.UninstallCli,
        TeardownAction.DeleteCliData,
    ];

    /// <summary>
    /// The real CLI data directory: its bundled JRE, its ~50 MB <c>main.jar</c>, and its first-run state.
    /// Removing it is what makes a re-install a genuinely fresh one.
    /// </summary>
    /// <remarks>Only the composition root should pass this in. Tests must supply a temp directory.</remarks>
    public static string DefaultCliDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android", "cli");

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
            InspectAvds(cancellationToken),
            InspectPathEntry(env),
            InspectAndroidHome(env),
            InspectLegacyRoot(),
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

        return outcomes;
    }

    TeardownOutcome Run(TeardownAction action, Action<string> onOutput, CancellationToken token) => action switch
    {
        TeardownAction.DeleteAllAvds => DeleteAllAvds(token),
        TeardownAction.RemovePathEntry => RemovePathEntry(),
        TeardownAction.ClearAndroidHome => ClearVariable(
            EnvironmentService.AndroidHomeVar, TeardownAction.ClearAndroidHome),
        TeardownAction.ClearLegacySdkRoot => ClearVariable(
            EnvironmentService.LegacySdkRootVar, TeardownAction.ClearLegacySdkRoot),
        TeardownAction.UninstallCli => UninstallCli(onOutput, token),
        TeardownAction.DeleteCliData => DeleteCliData(),
        _ => new TeardownOutcome(action, false, "Not implemented."),
    };

    // --- Environment ---

    TeardownItem InspectAndroidHome(EnvironmentReport env)
    {
        var user = editor.GetUserVariable(EnvironmentService.AndroidHomeVar);
        if (user is { Length: > 0 })
            return new TeardownItem(TeardownAction.ClearAndroidHome, "Clear ANDROID_HOME",
                $"Currently “{user}”, set for your user. Every Android tool will stop finding the SDK.", true);

        // Set machine-wide: clearing user scope achieves nothing, and Emuwren can't touch HKLM.
        if (env.AndroidHomeIsMachineWide)
            return new TeardownItem(TeardownAction.ClearAndroidHome, "Clear ANDROID_HOME",
                $"Set to “{env.AndroidHome}” for the whole machine, which needs admin rights to change. " +
                "Emuwren can't clear it, and clearing your user copy would do nothing.", false,
                Blocker: "machine-wide — needs admin");

        return new TeardownItem(TeardownAction.ClearAndroidHome, "Clear ANDROID_HOME",
            "Already unset.", false);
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
        var directory = cliDataDirectory();
        // Real Directory.Exists, deliberately — the same source DeleteCliData deletes through. Probing this
        // one through IFileProbe let the two disagree, so inspection could offer to delete a directory that
        // was already gone (or, worse, report one as gone when it wasn't).
        if (!Directory.Exists(directory))
            return new TeardownItem(TeardownAction.DeleteCliData, "Delete the CLI's data",
                "Nothing there.", false);

        return new TeardownItem(TeardownAction.DeleteCliData, "Delete the CLI's data",
            $"Deletes {directory} — the CLI's bundled Java runtime, its main.jar, and its first-run state. " +
            "Removing it makes a reinstall a genuinely fresh one.", true);
    }

    TeardownOutcome DeleteCliData()
    {
        var directory = cliDataDirectory();
        if (!Directory.Exists(directory))
            return new TeardownOutcome(TeardownAction.DeleteCliData, true, "The CLI had no data directory.");

        DeleteDirectory(directory);
        return new TeardownOutcome(TeardownAction.DeleteCliData, true, $"Deleted {directory}.");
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
                if (File.Exists(pointer)) File.Delete(pointer);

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

    IReadOnlyList<string> SafeRunningNames(CancellationToken token)
    {
        try
        {
            return adb.Devices(token)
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
    static void DeleteDirectory(string path)
    {
        const int attempts = 5;
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && i < attempts - 1)
            {
                Thread.Sleep(100 * (i + 1));
            }
        }
    }

    static string Label(TeardownAction action) => action switch
    {
        TeardownAction.DeleteAllAvds => "Delete every virtual device",
        TeardownAction.RemovePathEntry => "Remove platform-tools from PATH",
        TeardownAction.ClearAndroidHome => "Clear ANDROID_HOME",
        TeardownAction.ClearLegacySdkRoot => "Clear ANDROID_SDK_ROOT",
        TeardownAction.UninstallCli => "Uninstall the Android CLI",
        TeardownAction.DeleteCliData => "Delete the CLI's data",
        _ => action.ToString(),
    };

    static void Report(IProgress<OperationStepProgress>? p, string id, OperationStepState state, string? detail = null)
        => p?.Report(new OperationStepProgress(id, state) { Detail = detail });

    static void Stream(IProgress<OperationStepProgress>? p, string id, string line)
        => p?.Report(new OperationStepProgress(id, OperationStepState.Running) { Output = line });
}
