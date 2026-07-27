namespace Emuwren.Core.Cli;

/// <summary>
/// The Android CLI as a whole: where it is, what it reports about itself, and how to update it. The
/// other services (<c>SdkService</c>, <c>EmulatorService</c>) share the same <see cref="AndroidCliRunner"/>
/// rather than going through here — this is the "about the tool itself" surface Home reads.
/// </summary>
public sealed class AndroidCliService(AndroidCliRunner runner, AndroidCliInstaller installer)
{
    public AndroidCliRunner Runner { get; } = runner;
    public AndroidCliInstaller Installer { get; } = installer;

    /// <summary>Re-run discovery. Cheap — just filesystem probes.</summary>
    public AndroidCliLocation Locate() => Runner.Relocate();

    /// <summary>
    /// Read <c>android info</c>. Returns <see cref="AndroidCliInfo.Unknown"/> rather than throwing when
    /// the CLI is missing or unreadable, because Home renders this beside a "not installed" state and
    /// mustn't fall over on the way.
    /// </summary>
    public AndroidCliInfo ReadInfo(CancellationToken cancellationToken = default)
    {
        try { return AndroidCliInfo.Parse(Runner.Run(["info"], cancellationToken).Lines); }
        catch (AndroidCliMissingException) { return AndroidCliInfo.Unknown; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AndroidCliInfo.Unknown; }
    }

    /// <summary>
    /// Run <c>android update</c> to fetch a newer payload. The exit code can't be trusted, so success is
    /// judged the only way that holds: read the version back afterwards and see whether it moved.
    /// </summary>
    /// <returns>A user-facing sentence describing what happened.</returns>
    public string Update(IProgress<string>? output = null, CancellationToken cancellationToken = default)
    {
        var before = ReadInfo(cancellationToken).Version;

        var result = Runner.Run(["update"], cancellationToken, line => output?.Report(line));
        var after = ReadInfo(cancellationToken).Version;

        if (before is not null && after is not null && before != after)
            return $"Updated the Android CLI from {before} to {after}.";

        if (result.HasProblems)
            return $"The CLI reported: {result.ProblemText}";

        return after is null
            ? "Couldn't read the CLI's version after updating."
            : $"Already on the latest Android CLI ({after}).";
    }
}
