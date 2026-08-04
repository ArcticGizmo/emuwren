using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Operations;
using Emuwren.Core.Settings;

namespace Emuwren.Core.Sdk;

/// <summary>What a package operation ended up doing.</summary>
/// <param name="Succeeded">Every requested package was dealt with.</param>
/// <param name="Message">A user-facing sentence.</param>
/// <param name="Failed">The packages that didn't make it, with the reason.</param>
public sealed record SdkOperationResult(
    bool Succeeded,
    string Message,
    IReadOnlyDictionary<string, string> Failed);

/// <summary>
/// Lists and changes SDK packages through the Android CLI.
/// </summary>
/// <remarks>
/// Two shapes of decision run through here, both forced by §1.2 of the implementation plan — the CLI's
/// exit codes can't be trusted:
///
/// <list type="bullet">
/// <item><b>Listing</b> succeeds if the output parses as a package listing. A missing section header
/// throws rather than returning nothing, because an empty list would render as "you own no packages".</item>
/// <item><b>Installing and removing</b> are verified by <b>re-listing</b> and checking the package's
/// installed state actually changed. Nothing else is trustworthy: the tool has been observed exiting
/// non-zero on complete success.</item>
/// </list>
///
/// <para>
/// A third: <b>a package whose files are in use is refused before the CLI is called at all</b>, because the
/// CLI's own handling of that case is to throw and write a crash report. See <see cref="SdkPackageLocks"/>.
/// </para>
/// </remarks>
/// <param name="locks">Pre-flight for locked files. Optional so a test can leave it out, matching
/// <see cref="Emuwren.Core.Emulator.AdbService"/>; production always supplies it.</param>
/// <param name="adbServer">Used to stop the adb server before any package is replaced. Optional on the
/// same terms as <paramref name="locks"/>.</param>
public sealed class SdkService(
    AndroidCliRunner cli,
    ISettingsStore settings,
    SdkPackageLocks? locks = null,
    AdbServerGuard? adbServer = null,
    ApiLevelStore? apiLevels = null)
{
    /// <summary>Step ids the progress checklist reports against.</summary>
    public const string StepList = "sdk:list";
    public const string StepStopAdb = "sdk:adb";
    public const string StepApply = "sdk:apply";
    public const string StepVerify = "sdk:verify";

    /// <summary>
    /// Read the catalogue. <paramref name="includeAvailable"/> adds <c>--all</c>, which fetches the whole
    /// repository index (~600 packages) rather than just what's installed — slower, and the only way to
    /// see what could be installed.
    /// </summary>
    public SdkCatalog List(
        bool includeAvailable = true,
        string? pattern = null,
        CancellationToken cancellationToken = default)
    {
        List<string> args = ["sdk", "list"];
        if (includeAvailable) args.Add("--all");
        args.AddRange(ChannelFlags());
        // The pattern is positional and must come last.
        if (pattern is { Length: > 0 }) args.Add(pattern);

        var output = cli.Run(args, cancellationToken);
        var catalog = new SdkCatalog(SdkPackageParser.Parse(output.Lines));

        // Scrape the system-image API levels off any full listing and persist them, so the "define emulator"
        // dropdown has a cheap, up-to-date source. Only a full listing (no pattern) is representative — a
        // filtered search would otherwise overwrite the list with a handful.
        if (includeAvailable && pattern is null && apiLevels is not null)
        {
            var levels = catalog.SystemImageApiLabels;
            if (levels.Count > 0) apiLevels.Write(levels);
        }

        return catalog;
    }

    /// <summary>The row every package operation opens with. See <see cref="StopAdbServer"/> for why.</summary>
    public static OperationStep StopAdbStep() => new(StepStopAdb, "Stop the adb server");

    /// <summary>The checklist for installing <paramref name="paths"/>, one sub-row per package.</summary>
    public static IReadOnlyList<OperationStep> PlanInstall(IReadOnlyList<string> paths)
        => Plan(paths, paths.Count == 1 ? "Install 1 package" : $"Install {paths.Count} packages");

    /// <summary>The checklist for removing <paramref name="paths"/>.</summary>
    public static IReadOnlyList<OperationStep> PlanRemove(IReadOnlyList<string> paths)
        => Plan(paths, paths.Count == 1 ? "Remove 1 package" : $"Remove {paths.Count} packages");

    /// <summary>The checklist for updating <paramref name="paths"/>.</summary>
    public static IReadOnlyList<OperationStep> PlanUpdate(IReadOnlyList<string> paths)
        => Plan(paths, paths.Count == 1 ? "Update 1 package" : $"Update {paths.Count} packages");

    /// <summary>The checklist for updating everything installed — one CLI call, so no per-package rows.</summary>
    public static IReadOnlyList<OperationStep> PlanUpdateAll() =>
    [
        StopAdbStep(),
        new(StepApply, "Update installed packages"),
        new(StepVerify, "Confirm what's installed"),
    ];

    static IReadOnlyList<OperationStep> Plan(IReadOnlyList<string> paths, string applyLabel)
    {
        var steps = new List<OperationStep> { StopAdbStep(), new(StepApply, applyLabel) };
        for (var i = 0; i < paths.Count; i++)
            steps.Add(new OperationStep(SubStepId(i), paths[i]) { SubStep = true });
        steps.Add(new OperationStep(StepVerify, "Confirm what's installed"));
        return steps;
    }

    /// <summary>
    /// Install each of <paramref name="paths"/>, one package per invocation rather than one call for the
    /// lot: a single bad package in a batch would otherwise take the whole batch down with it, and the
    /// user would have no way to tell which one was at fault.
    /// </summary>
    public SdkOperationResult Install(
        IReadOnlyList<string> paths,
        IProgress<OperationStepProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => Apply(paths, install: true, progress, cancellationToken);

    /// <summary>Remove each of <paramref name="paths"/>.</summary>
    public SdkOperationResult Remove(
        IReadOnlyList<string> paths,
        IProgress<OperationStepProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => Apply(paths, install: false, progress, cancellationToken);

    /// <summary>
    /// Update packages. With no <paramref name="paths"/> this is <c>android sdk update</c>, which updates
    /// everything installed.
    /// </summary>
    public SdkOperationResult Update(
        IReadOnlyList<string>? paths = null,
        IProgress<OperationStepProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (paths is { Count: > 0 })
            return Apply(paths, install: true, progress, cancellationToken, verb: "update");

        StopAdbServer(progress, cancellationToken);
        Report(progress, StepApply, OperationStepState.Running);

        // "Update everything" rewrites platform-tools among others, so the whole SDK is the target here.
        if (locks?.BlockerForWholeSdk() is { } blocked)
        {
            Report(progress, StepApply, OperationStepState.Error, "files in use");
            Report(progress, StepVerify, OperationStepState.Pending);
            return new SdkOperationResult(false, $"Update failed: {blocked}",
                new Dictionary<string, string>());
        }

        var output = cli.Run(["sdk", "update", .. ChannelFlags()], cancellationToken,
            line => Stream(progress, StepApply, line));

        if (output.HasProblems)
        {
            Report(progress, StepApply, OperationStepState.Error, output.Problems[0]);
            return new SdkOperationResult(false, $"Update failed: {output.ProblemText}",
                new Dictionary<string, string>());
        }

        Report(progress, StepApply, OperationStepState.Done);
        Report(progress, StepVerify, OperationStepState.Done, "not needed");
        return new SdkOperationResult(true, "Updated every installed package.",
            new Dictionary<string, string>());
    }

    SdkOperationResult Apply(
        IReadOnlyList<string> paths,
        bool install,
        IProgress<OperationStepProgress>? progress,
        CancellationToken cancellationToken,
        string? verb = null)
    {
        var failed = new Dictionary<string, string>();

        StopAdbServer(progress, cancellationToken);
        Report(progress, StepApply, OperationStepState.Running);

        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            var step = SubStepId(i);
            Report(progress, step, OperationStepState.Running);

            // Checked per package and immediately before its own invocation, not once up front: a
            // multi-package run takes minutes, and adb comes back the moment anything asks it a question.
            if (locks?.Blocker(path) is { } blocked)
            {
                failed[path] = blocked;
                Report(progress, step, OperationStepState.Error, "files in use");
                continue;
            }

            try
            {
                var command = verb ?? (install ? "install" : "remove");
                // Channel flags apply to install/update, not remove — passing --canary to a removal
                // would be rejected as an unknown option.
                var flags = command == "remove" ? Array.Empty<string>() : ChannelFlags();
                var output = cli.Run(["sdk", command, path, .. flags], cancellationToken,
                    line => Stream(progress, step, line));

                if (output.HasProblems)
                {
                    failed[path] = output.ProblemText;
                    Report(progress, step, OperationStepState.Error, output.Problems[0]);
                }
                else
                {
                    Report(progress, step, OperationStepState.Done);
                }
            }
            catch (OperationCanceledException)
            {
                // Leave the remaining rows pending — they genuinely never ran.
                Report(progress, step, OperationStepState.Warning, "cancelled");
                throw;
            }
            catch (Exception ex)
            {
                failed[path] = ex.Message;
                Report(progress, step, OperationStepState.Error, ex.Message);
            }
        }

        Report(progress, StepApply,
            failed.Count == 0 ? OperationStepState.Done
            : failed.Count == paths.Count ? OperationStepState.Error
            : OperationStepState.Warning);

        // Verify against a fresh listing rather than trusting what just happened. This is the only
        // trustworthy signal that the packages really are (or aren't) there.
        Report(progress, StepVerify, OperationStepState.Running);
        var unverified = Verify(paths.Where(p => !failed.ContainsKey(p)).ToArray(), install, cancellationToken);
        foreach (var path in unverified)
            failed.TryAdd(path, install
                ? "the CLI reported success but the package still isn't installed"
                : "the CLI reported success but the package is still installed");

        Report(progress, StepVerify,
            failed.Count == 0 ? OperationStepState.Done : OperationStepState.Warning,
            failed.Count == 0 ? null : $"{failed.Count} not confirmed");

        return Summarise(paths, install, failed, verb);
    }

    /// <summary>
    /// Stop the adb server before any package is replaced.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Done unconditionally rather than only when something is demonstrably blocked. adb is started
    /// implicitly by almost any adb command, so it reappears between a check and the delete that follows
    /// it, and the failure that produces is a Java stack trace in a crash report rather than anything the
    /// user can act on. Stopping first is cheap — the next adb command starts a new server.
    /// </para>
    /// <para>
    /// <b>Best effort by design.</b> A server that won't die is a warning, not a reason to abandon the
    /// operation: most packages have nothing to do with <c>platform-tools</c> and will install perfectly
    /// well regardless. The per-package check in <see cref="Apply"/> is what still refuses the ones that
    /// genuinely can't be replaced, so carrying on here can't reintroduce the crash.
    /// </para>
    /// </remarks>
    void StopAdbServer(IProgress<OperationStepProgress>? progress, CancellationToken cancellationToken)
    {
        if (adbServer is null)
        {
            Report(progress, StepStopAdb, OperationStepState.Done, "not checked");
            return;
        }

        Report(progress, StepStopAdb, OperationStepState.Running);
        try
        {
            // Status comes from the process list, so asking is not itself a way to start one.
            if (!adbServer.Status().Running)
            {
                Report(progress, StepStopAdb, OperationStepState.Done, "wasn't running");
                return;
            }

            var result = adbServer.Stop(line => Stream(progress, StepStopAdb, line), cancellationToken);
            Report(progress, StepStopAdb,
                result.Stopped ? OperationStepState.Done : OperationStepState.Warning,
                result.Stopped ? (result.Forced ? "terminated" : "stopped") : result.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Report(progress, StepStopAdb, OperationStepState.Warning, ex.Message);
        }
    }

    /// <summary>
    /// Which of <paramref name="paths"/> did <b>not</b> reach the expected installed state. An unreadable
    /// listing means we can't say, so nothing is reported as unverified — better to stay quiet than to
    /// invent failures for packages that may well be fine.
    /// </summary>
    IReadOnlyList<string> Verify(IReadOnlyList<string> paths, bool shouldBeInstalled, CancellationToken token)
    {
        if (paths.Count == 0) return [];

        try
        {
            var catalog = List(includeAvailable: true, cancellationToken: token);
            var byPath = catalog.Packages.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);

            return paths
                .Where(path => !byPath.TryGetValue(path, out var package) || package.Installed != shouldBeInstalled)
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    static SdkOperationResult Summarise(
        IReadOnlyList<string> paths, bool install, Dictionary<string, string> failed, string? verb)
    {
        var action = verb ?? (install ? "install" : "remove");
        var done = paths.Count - failed.Count;

        if (failed.Count == 0)
            return new SdkOperationResult(true,
                $"{Verbed(action)} {done} package{(done == 1 ? "" : "s")}.", failed);

        if (done == 0)
            return new SdkOperationResult(false,
                $"Couldn't {action} {(paths.Count == 1 ? "the package" : "any of the packages")}. " +
                First(failed), failed);

        return new SdkOperationResult(false,
            $"{Verbed(action)} {done} of {paths.Count}; {failed.Count} failed. " + First(failed), failed);
    }

    static string Verbed(string action) => action switch
    {
        "install" => "Installed",
        "remove" => "Removed",
        "update" => "Updated",
        _ => action,
    };

    static string First(Dictionary<string, string> failed)
    {
        var (path, reason) = failed.First();
        return $"{path}: {reason}";
    }

    /// <summary>
    /// The channel flags for the user's setting. These belong to the <i>subcommand</i>, unlike
    /// <c>--sdk</c> which is global — so they're appended here rather than in the runner.
    /// </summary>
    string[] ChannelFlags() => settings.Get().Channel switch
    {
        SdkChannel.Beta => ["--beta"],
        SdkChannel.Canary => ["--canary"],
        _ => [],
    };

    static string SubStepId(int index) => $"{StepApply}:{index}";

    static void Report(IProgress<OperationStepProgress>? p, string id, OperationStepState state, string? detail = null)
        => p?.Report(new OperationStepProgress(id, state) { Detail = detail });

    static void Stream(IProgress<OperationStepProgress>? p, string id, string line)
        => p?.Report(new OperationStepProgress(id, OperationStepState.Running) { Output = line });
}
