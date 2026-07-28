using Emuwren.Core.Cli;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Emulator;

/// <summary>An AVD plus whatever is running it right now.</summary>
/// <param name="Avd">The device as configured on disk.</param>
/// <param name="Running">The emulator process adb can see, or null when it isn't running.</param>
public sealed record AvdStatus(AvdInfo Avd, RunningAvd? Running)
{
    public bool IsRunning => Running is not null;

    /// <summary>Running and finished booting.</summary>
    public bool IsReady => Running is { Ready: true };

    /// <summary>"Running (emulator-5554)", "Starting…", or "Stopped".</summary>
    public string StateLabel => Running switch
    {
        { Ready: true } r => $"Running ({r.Serial})",
        { } r => $"Starting… ({r.Serial})",
        _ => "Stopped",
    };
}

/// <summary>
/// The emulator surface: lifecycle through the Android CLI, everything else through the SDK's own binaries.
/// </summary>
/// <remarks>
/// The split is forced by what each tool offers. <c>android emulator</c> can create from a profile, list,
/// start, stop and remove — and nothing else: no hardware settings, no device state, no logs. So
/// configuration comes from each AVD's <c>config.ini</c> (<see cref="AvdStore"/>), device state and logs
/// from <c>adb</c> (<see cref="AdbService"/>), and wiping from <c>emulator.exe</c>.
///
/// Listing reads the <b>disk</b>, not <c>android emulator list</c>. The CLI's list gives names only, while
/// the store gives names and full configuration in one pass — and the disk is the authority anyway.
/// </remarks>
public sealed class EmulatorService(
    AndroidCliRunner cli,
    IProcessRunner runner,
    AvdStore store,
    AdbService adb,
    SdkTools tools)
{
    /// <summary>The store this service reads, exposed so the UI can save hardware edits through it.</summary>
    public AvdStore Store { get; } = store;

    /// <summary>Every AVD, with its running state resolved from adb.</summary>
    public IReadOnlyList<AvdStatus> List(CancellationToken cancellationToken = default)
    {
        var avds = Store.List();
        var running = SafeDevices(cancellationToken);

        return avds.Select(avd => new AvdStatus(avd, Match(running, avd.Name))).ToArray();
    }

    /// <summary>
    /// Emulators adb can see that don't correspond to a known AVD — a device started outside Emuwren, or
    /// an AVD that has since been deleted. Worth surfacing rather than silently ignoring.
    /// </summary>
    public IReadOnlyList<RunningAvd> Unmatched(CancellationToken cancellationToken = default)
    {
        var names = Store.List().Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SafeDevices(cancellationToken)
            .Where(d => d.IsEmulator && (d.AvdName is null || !names.Contains(d.AvdName)))
            .ToArray();
    }

    /// <summary>The device profiles <c>emulator create</c> accepts, e.g. <c>medium_phone</c>.</summary>
    public IReadOnlyList<string> Profiles(CancellationToken cancellationToken = default)
    {
        var output = cli.Run(["emulator", "create", "--list-profiles"], cancellationToken);
        // The CLI prints one bare profile name per line; anything with whitespace is a usage banner.
        return output.Lines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.Contains(' ') && !l.StartsWith('-'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Step ids the create checklist reports against.</summary>
    public const string StepCreate = "emulator:create";
    public const string StepCreateVerify = "emulator:createVerify";

    /// <summary>
    /// The checklist shown while an AVD is created, so the operation isn't a frozen button.
    /// </summary>
    /// <remarks>
    /// <c>emulator create</c> resolves a system image for the profile and will <b>download one if it
    /// isn't already installed</b>, which can take minutes on a slow line. With no checklist that is
    /// indistinguishable from a hang, and the download — the single most useful thing to know — happens
    /// entirely out of sight.
    /// </remarks>
    public static IReadOnlyList<OperationStep> PlanCreate(string profile) =>
    [
        new(StepCreate, $"Create an AVD from “{profile}”"),
        new(StepCreateVerify, "Confirm it appeared"),
    ];

    /// <summary>Create an AVD from a profile. The CLI names it after the profile.</summary>
    /// <param name="progress">Reports against <see cref="PlanCreate"/>, streaming the CLI's output as it
    /// arrives — including anything it says about fetching a system image.</param>
    /// <returns>The name of the AVD that appeared, which the CLI derives and doesn't announce.</returns>
    public string Create(
        string profile,
        IProgress<OperationStepProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var before = Store.List().Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        string[] args = ["emulator", "create", profile];

        Report(progress, StepCreate, OperationStepState.Running);
        // Echo the command above its own output. The CLI doesn't say what it was asked to do, so this is
        // the difference between "something is happening" and "this is what is happening".
        Stream(progress, StepCreate, $"> {cli.CommandLine(args)}");

        var output = cli.Run(args, cancellationToken, line => Stream(progress, StepCreate, line));
        if (output.HasProblems)
        {
            Report(progress, StepCreate, OperationStepState.Error, output.Problems[0]);
            Report(progress, StepCreateVerify, OperationStepState.Pending);
            throw new InvalidOperationException(output.ProblemText);
        }
        Report(progress, StepCreate, OperationStepState.Done);

        // Verify by looking at the disk rather than trusting the exit code, and report what actually
        // appeared — the CLI derives the name from the profile and doesn't tell you what it chose.
        Report(progress, StepCreateVerify, OperationStepState.Running);
        var created = Store.List().FirstOrDefault(a => !before.Contains(a.Name));
        if (created is not null)
        {
            // Name *and* image. `emulator create` takes a profile and nothing else — no API level, no
            // variant, no ABI — so which image it picked is a decision made on the user's behalf, and
            // reading it back off disk is the only way they get told what it chose.
            Report(progress, StepCreateVerify, OperationStepState.Done,
                created.Summary is { Length: > 0 } summary ? $"{created.Name} — {summary}" : created.Name);
            return created.Name;
        }

        // Creating an AVD that already exists is a no-op, not a failure.
        if (before.Contains(profile))
        {
            Report(progress, StepCreateVerify, OperationStepState.Warning, "already existed");
            return profile;
        }

        Report(progress, StepCreateVerify, OperationStepState.Error, "nothing new on disk");
        throw new InvalidOperationException(
            $"The CLI reported success but no new AVD appeared in {Store.Root}.");
    }

    static void Report(IProgress<OperationStepProgress>? p, string id, OperationStepState state, string? detail = null)
        => p?.Report(new OperationStepProgress(id, state) { Detail = detail });

    static void Stream(IProgress<OperationStepProgress>? p, string id, string line)
        => p?.Report(new OperationStepProgress(id, OperationStepState.Running) { Output = line });

    /// <summary>
    /// Start an AVD. <b>Blocks until the emulator has finished booting</b> — that's the CLI's documented
    /// behaviour, not a choice here — so callers must run this off the UI thread and offer a cancel.
    /// </summary>
    public void Start(
        string name, bool coldBoot = false,
        Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        List<string> args = ["emulator", "start"];
        if (coldBoot) args.Add("--cold");
        args.Add(name);

        var output = cli.Run(args, cancellationToken, onOutput);
        if (output.HasProblems)
            throw new InvalidOperationException(output.ProblemText);
    }

    /// <summary>
    /// Stop the emulator running <paramref name="name"/>. The CLI's <c>stop</c> takes a device serial, not
    /// an AVD name, so the serial is resolved from adb first.
    /// </summary>
    public void Stop(string name, CancellationToken cancellationToken = default)
    {
        var device = Match(SafeDevices(cancellationToken), name)
            ?? throw new InvalidOperationException($"“{name}” doesn't appear to be running.");

        var output = cli.Run(["emulator", "stop", device.Serial], cancellationToken);
        if (output.HasProblems)
            throw new InvalidOperationException(output.ProblemText);
    }

    /// <summary>Delete an AVD. Refuses while it's running, since that leaves a half-deleted device behind.</summary>
    public void Remove(string name, CancellationToken cancellationToken = default)
    {
        if (Match(SafeDevices(cancellationToken), name) is not null)
            throw new InvalidOperationException($"Stop “{name}” before deleting it.");

        var output = cli.Run(["emulator", "remove", name], cancellationToken);
        if (output.HasProblems)
            throw new InvalidOperationException(output.ProblemText);
    }

    /// <summary>
    /// Wipe an AVD's user data by launching it with <c>-wipe-data</c>, which is the only supported way to
    /// do it. Must be stopped first.
    /// </summary>
    /// <remarks>
    /// Goes through <c>emulator.exe</c> because the Android CLI has no equivalent, and passes
    /// <see cref="AvdStore.ToolEnvironment"/> so the tool looks for the AVD where Emuwren found it — without
    /// <c>ANDROID_AVD_HOME</c>, <c>emulator.exe</c> finds no AVDs at all on a stock Windows machine.
    /// </remarks>
    public void WipeData(
        string name, Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        if (Match(SafeDevices(cancellationToken), name) is not null)
            throw new InvalidOperationException($"Stop “{name}” before wiping its data.");

        var result = runner.Run(tools.RequireEmulator(),
            ["-avd", name, "-wipe-data", "-no-snapshot-load"],
            workingDirectory: null, cancellationToken, onOutput, Store.ToolEnvironment);

        if (!result.Success)
            throw new InvalidOperationException(
                $"emulator.exe exited {result.ExitCode}. {result.StdErr.Trim()}".Trim());
    }

    /// <summary>
    /// The AVD names <c>emulator.exe</c> itself can see. Only used as a diagnostic: a mismatch against
    /// <see cref="AvdStore.List"/> means the tool is looking somewhere else, which is exactly the failure
    /// <see cref="AvdStore.ToolEnvironment"/> exists to prevent.
    /// </summary>
    public IReadOnlyList<string> ToolVisibleAvds(CancellationToken cancellationToken = default)
    {
        if (tools.EmulatorPath is not { } emulator) return [];

        try
        {
            var result = runner.Run(emulator, ["-list-avds"],
                workingDirectory: null, cancellationToken, null, Store.ToolEnvironment);
            return result.Success ? result.OutLines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray() : [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>Devices, swallowing an absent or unhappy adb — a missing adb is a status, not a crash.</summary>
    IReadOnlyList<RunningAvd> SafeDevices(CancellationToken cancellationToken)
    {
        try { return adb.Devices(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
    }

    static RunningAvd? Match(IReadOnlyList<RunningAvd> devices, string name)
        => devices.FirstOrDefault(d =>
            string.Equals(d.AvdName, name, StringComparison.OrdinalIgnoreCase));
}
