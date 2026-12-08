using Emuwren.Core.Doctor;
using Emuwren.Core.Emulator;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Setup;

/// <summary>
/// Builds the guided setup flow Home shows: runs the doctor checks, then folds in the two disk-state
/// questions the checks don't answer — whether <c>platform-tools</c> and the <c>emulator</c> are installed,
/// and how many system images are on disk — and hands the lot to <see cref="SetupPlanBuilder"/>.
/// </summary>
/// <remarks>
/// <para>
/// Read-only, and blocking (the doctor run shells out to the CLI), so call it off the UI thread. The disk
/// probes are the same fast, offline, disk-authoritative reads the rest of the app uses — no network, no
/// adb, nothing that mutates.
/// </para>
/// <para>
/// <b>The SDK root falls back to the CLI's own path.</b> The rest of the app resolves the SDK from
/// <c>ANDROID_HOME</c> (or the override), but the guided flow deliberately installs packages (steps 3–4)
/// <i>before</i> it asks the user to set <c>ANDROID_HOME</c> (step 5). If detection required
/// <c>ANDROID_HOME</c>, the flow would be circular — you couldn't see that platform-tools had installed
/// until you'd set a variable a later step is about to offer. So when <c>ANDROID_HOME</c> isn't set,
/// detection uses the SDK path the CLI itself reports (<see cref="DoctorReport.SuggestedAndroidHome"/>),
/// which is exactly where the CLI puts what it installs.
/// </para>
/// </remarks>
/// <param name="overrideRoot">The SDK path override, if any. Only consulted to <i>label</i> the root —
/// <see cref="SdkTools.SdkRoot"/> already folds the override in — so the doctor report can say which of the
/// two the probed folder came from.</param>
public sealed class SetupService(
    DoctorService doctor, SdkTools tools, IFileProbe probe, Func<string?>? overrideRoot = null)
{
    public SetupPlan Run(CancellationToken cancellationToken = default)
    {
        var report = doctor.Run(cancellationToken);

        var (root, source) = ResolveRoot(report);

        var platformTools = Exists(root, "platform-tools", "adb.exe");
        var emulator = Exists(root, "emulator", "emulator.exe");
        var imageCount = new SystemImageStore(() => root).List().Count;

        return SetupPlanBuilder.Build(report, platformTools, emulator, imageCount) with
        {
            Detection = new SdkDetection(root, source, platformTools, emulator, imageCount),
        };
    }

    (string? Root, SdkRootSource Source) ResolveRoot(DoctorReport report)
    {
        if (overrideRoot?.Invoke() is { Length: > 0 } over) return (over, SdkRootSource.Override);
        if (tools.SdkRoot is { Length: > 0 } home) return (home, SdkRootSource.AndroidHome);
        if (report.SuggestedAndroidHome is { Length: > 0 } cli) return (cli, SdkRootSource.CliReported);
        return (null, SdkRootSource.None);
    }

    bool Exists(string? root, string package, string file)
        => root is { Length: > 0 } && probe.FileExists(Path.Combine(root, package, file));
}
