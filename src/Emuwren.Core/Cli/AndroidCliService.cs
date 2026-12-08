namespace Emuwren.Core.Cli;

/// <summary>
/// The Android CLI as a whole: where it is, what it reports about itself, and how to update it. The
/// other services (<c>SdkService</c>, <c>EmulatorService</c>) share the same <see cref="AndroidCliRunner"/>
/// rather than going through here — this is the "about the tool itself" surface Home reads.
/// </summary>
public sealed class AndroidCliService(AndroidCliRunner runner, AndroidCliInstaller installer, CliInfoCache infoCache)
{
    public AndroidCliRunner Runner { get; } = runner;
    public AndroidCliInstaller Installer { get; } = installer;

    /// <summary>Re-run discovery. Cheap — just filesystem probes.</summary>
    public AndroidCliLocation Locate() => Runner.Relocate();

    /// <summary>Whether the CLI's bundled JRE has been launched this session — see
    /// <see cref="AndroidCliRunner.HasLaunched"/>.</summary>
    public bool HasLaunched => Runner.HasLaunched;

    /// <summary>
    /// Launch the CLI once, early and in the background, so the first command a user actually waits on
    /// doesn't pay the cold start. <c>android.exe</c> is a launcher (§1.7): every invocation spins up a
    /// bundled JRE and loads a ~50 MB jar, which off a cold disk cache is the ~20-second wait otherwise met
    /// the first time the SDK page opens. One cheap <c>info</c> call primes the JRE, pulls that jar into the
    /// OS file cache, and — a free bonus — refreshes the cached <c>android info</c> that Home reads.
    /// </summary>
    /// <remarks>Best-effort and silent: when the CLI isn't installed yet there's nothing to warm, and a
    /// warm-up that fails just leaves the first real command to pay what it would have anyway. Never throws.</remarks>
    public void Warm(CancellationToken cancellationToken = default)
    {
        if (!Runner.EnsureLocated().Found) return;
        try { ReadInfoFresh(cancellationToken); }
        catch { /* warming is a courtesy, never a failure */ }
    }

    /// <summary>
    /// Read <c>android info</c>, from the cache when the CLI executable hasn't changed since it was last
    /// read (<see cref="CliInfoCache"/>) — this is the one check slow enough to be worth caching, since it
    /// launches the CLI's bundled JRE. Returns <see cref="AndroidCliInfo.Unknown"/> rather than throwing
    /// when the CLI is missing or unreadable, because Home renders this beside a "not installed" state and
    /// mustn't fall over on the way.
    /// </summary>
    public AndroidCliInfo ReadInfo(CancellationToken cancellationToken = default)
    {
        var location = Runner.EnsureLocated();
        if (!location.Found) return AndroidCliInfo.Unknown;

        return infoCache.Read(location, Runner.SdkSource()) ?? ReadInfoFresh(cancellationToken);
    }

    /// <summary>Actually run <c>android info</c>, and cache what it said against the current executable.</summary>
    AndroidCliInfo ReadInfoFresh(CancellationToken cancellationToken)
    {
        try
        {
            // Taken before the call so the entry is keyed to what the CLI was actually run with.
            var source = Runner.SdkSource();
            var info = AndroidCliInfo.Parse(Runner.Run(["info"], cancellationToken).Lines);
            if (info != AndroidCliInfo.Unknown) infoCache.Write(Runner.Location, info, source);
            return info;
        }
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
        // Both reads bypass the cache and rewrite it: an update moves the payload version without
        // necessarily touching the launcher, which is the one thing the cache's signature can't see.
        var before = ReadInfoFresh(cancellationToken).Version;

        var result = Runner.Run(["update"], cancellationToken, line => output?.Report(line));
        var after = ReadInfoFresh(cancellationToken).Version;

        if (before is not null && after is not null && before != after)
            return $"Updated the Android CLI from {before} to {after}.";

        if (result.HasProblems)
            return $"The CLI reported: {result.ProblemText}";

        return after is null
            ? "Couldn't read the CLI's version after updating."
            : $"Already on the latest Android CLI ({after}).";
    }
}
