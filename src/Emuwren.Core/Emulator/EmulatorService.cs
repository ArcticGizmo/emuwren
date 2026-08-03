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

    /// <summary>Installed system images, found under the same SDK root the other tools use.</summary>
    readonly SystemImageStore images = new(() => tools.SdkRoot);

    /// <summary>The parsed hardware-properties.ini, once read; <see cref="HardwareSchema.Empty"/> until then.</summary>
    HardwareSchema? schema;

    /// <summary>
    /// The emulator's config.ini schema, from its <c>hardware-properties.ini</c>. Read once and cached; while
    /// the emulator isn't installed it stays empty and is retried, so installing it later still takes effect.
    /// </summary>
    public HardwareSchema HardwareSchema()
    {
        if (schema is { Count: > 0 }) return schema;

        if (tools.HardwarePropertiesPath is not { } path || !File.Exists(path))
            return Emulator.HardwareSchema.Empty;

        try { return schema = Emulator.HardwareSchema.Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Emulator.HardwareSchema.Empty;
        }
    }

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

    /// <summary>The system images installed under the SDK root, for the create form's image picker.</summary>
    public IReadOnlyList<SystemImage> SystemImages() => images.List();

    /// <summary>Step ids the create checklist reports against.</summary>
    public const string StepCreate = "emulator:create";
    public const string StepCreateVerify = "emulator:createVerify";

    /// <summary>
    /// The checklist shown while an AVD is created. Synthesising an AVD is fast — it's two files on disk,
    /// with no tool and no download (the image is chosen from ones already installed) — but the checklist
    /// keeps the create modal consistent with every other operation, and gives the verify step somewhere to
    /// report what actually landed.
    /// </summary>
    public static IReadOnlyList<OperationStep> PlanCreate(string name) =>
    [
        new(StepCreate, $"Write the files for “{name}”"),
        new(StepCreateVerify, "Confirm it appeared"),
    ];

    /// <summary>
    /// Create an AVD from a blueprint — a chosen device, system image, name and resources — by writing its
    /// files directly (see <see cref="AvdStore.Create"/>). The Android CLI can't create with this control
    /// and there's no <c>avdmanager</c> to fall back on, so nothing is shelled out.
    /// </summary>
    /// <returns>The name of the AVD that appeared.</returns>
    public string Create(
        AvdBlueprint blueprint,
        IProgress<OperationStepProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Report(progress, StepCreate, OperationStepState.Running);
        Stream(progress, StepCreate,
            $"Creating “{blueprint.Name}” — {blueprint.Device.DisplayName}, {blueprint.Image.Display}.");

        AvdInfo created;
        try
        {
            created = Store.Create(blueprint);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Report(progress, StepCreate, OperationStepState.Error, ex.Message);
            Report(progress, StepCreateVerify, OperationStepState.Pending);
            throw;
        }
        Report(progress, StepCreate, OperationStepState.Done);

        // Store.Create already read it back, but reporting from that same AvdInfo keeps the verify step
        // honest about what landed rather than trusting the write blind.
        Report(progress, StepCreateVerify, OperationStepState.Running);
        Report(progress, StepCreateVerify, OperationStepState.Done,
            created.Summary is { Length: > 0 } summary ? $"{created.Name} — {summary}" : created.Name);
        return created.Name;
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
