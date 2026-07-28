using Emuwren.Core.Settings;
using Emuwren.Core.Store;

namespace Emuwren.Core.Sdk;

/// <summary>A catalogue read back from disk, with when it was fetched.</summary>
/// <param name="Catalog">The packages, re-derived rather than trusted verbatim — see the remarks on
/// <see cref="SdkCatalogCache"/>.</param>
/// <param name="FetchedAt">When the CLI was actually asked. Shown to the user, because a cached listing
/// that's a week old is a different thing from one that's a minute old.</param>
public sealed record CachedSdkCatalog(SdkCatalog Catalog, DateTimeOffset FetchedAt)
{
    /// <summary>"just now", "20 minutes ago", "3 days ago" — how the age reads in a status line.</summary>
    public string Age(DateTimeOffset now)
    {
        var elapsed = now - FetchedAt;
        if (elapsed < TimeSpan.Zero) return "just now";        // clock moved back; don't say "-3 hours ago"
        if (elapsed < TimeSpan.FromMinutes(1)) return "just now";
        if (elapsed < TimeSpan.FromHours(1)) return Plural((int)elapsed.TotalMinutes, "minute");
        if (elapsed < TimeSpan.FromDays(1)) return Plural((int)elapsed.TotalHours, "hour");
        return Plural((int)elapsed.TotalDays, "day");
    }

    static string Plural(int count, string unit) => $"{count} {unit}{(count == 1 ? "" : "s")} ago";
}

/// <summary>
/// The last package listing, on disk, so the SDK page can show something the instant it opens.
/// </summary>
/// <remarks>
/// <para>
/// <c>android sdk list --all</c> fetches the whole repository index over the network and takes seconds.
/// That's tolerable once, but it means the page opens empty every time. The cache turns the wait into a
/// background refresh over a list that's already on screen.
/// </para>
/// <para>
/// <b>Only the CLI's own three columns are persisted.</b> Everything else on <see cref="SdkPackage"/> —
/// category, API level and its sort key, variant, ABI — is derived from the path by
/// <see cref="SdkPackageParser.Describe"/>, and is re-derived on read. Persisting it would mean a cache
/// written by an older build could contradict the current parser, which is a bug that would only appear
/// on machines that happen to have a stale file.
/// </para>
/// <para>
/// <b>A cache from different settings is not a cache.</b> The channel changes which versions the listing
/// contains and the SDK override changes which installation it describes, so both are recorded and a
/// mismatch reads as "nothing cached" rather than as stale-but-usable.
/// </para>
/// </remarks>
public sealed class SdkCatalogCache(IEmuwrenPaths paths)
{
    /// <summary>
    /// Bumped when <see cref="Entry"/> changes shape. An older file then reads as absent rather than
    /// being coerced into the new form.
    /// </summary>
    public const int CurrentVersion = 1;

    /// <summary>What actually goes in the file. Flat and boring on purpose — it has to survive upgrades.</summary>
    /// <param name="Version">Schema stamp, see <see cref="CurrentVersion"/>.</param>
    /// <param name="Channel">The channel the listing was fetched on.</param>
    /// <param name="SdkPath">The SDK override in force at the time, or null for "wherever the CLI puts it".</param>
    /// <param name="FetchedAt">When the CLI was asked.</param>
    /// <param name="Packages">The CLI's own columns, nothing derived.</param>
    public sealed record Entry(
        int Version,
        SdkChannel Channel,
        string? SdkPath,
        DateTimeOffset FetchedAt,
        IReadOnlyList<Entry.Package> Packages)
    {
        /// <param name="Path">The package id, e.g. <c>build-tools/35.0.0</c>.</param>
        /// <param name="Version">The version string, verbatim.</param>
        /// <param name="Description">The CLI's description.</param>
        /// <param name="Installed">Was it on disk when this was written.</param>
        /// <param name="AvailableVersion">The newer version on offer, when there was one.</param>
        /// <param name="MoreVersions">The CLI's <c>(+N)</c> marker.</param>
        public sealed record Package(
            string Path,
            string Version,
            string Description,
            bool Installed,
            string? AvailableVersion,
            int MoreVersions);
    }

    /// <summary>
    /// The cached catalogue for these settings, or null when there isn't one, it was written by a
    /// different build, or it describes a different channel or SDK.
    /// </summary>
    /// <remarks>Never throws. A cache that can't be read is a cache miss — it exists to save a few
    /// seconds, and must not be able to stop the page loading.</remarks>
    public CachedSdkCatalog? Read(SdkChannel channel, string? sdkPath)
    {
        try
        {
            if (JsonFile.Read<Entry>(paths.SdkCacheFile) is not { } entry) return null;
            if (entry.Version != CurrentVersion) return null;
            if (entry.Channel != channel) return null;
            if (!SameSdk(entry.SdkPath, sdkPath)) return null;
            if (entry.Packages is not { Count: > 0 }) return null;

            var packages = entry.Packages
                .Select(p => SdkPackageParser.Describe(new SdkPackage(
                    p.Path, p.Version, p.Description, p.Installed, p.AvailableVersion, p.MoreVersions)))
                .ToArray();

            return new CachedSdkCatalog(new SdkCatalog(packages), entry.FetchedAt);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Write <paramref name="catalog"/> as the cache for these settings.
    /// </summary>
    /// <remarks>Never throws, for the same reason <see cref="Read"/> doesn't: failing to write a
    /// convenience file must not turn a successful install into a reported failure.</remarks>
    public void Write(SdkCatalog catalog, SdkChannel channel, string? sdkPath, DateTimeOffset fetchedAt)
    {
        try
        {
            JsonFile.Write(paths.SdkCacheFile, new Entry(
                CurrentVersion,
                channel,
                Normalise(sdkPath),
                fetchedAt,
                catalog.Packages
                    .Select(p => new Entry.Package(
                        p.Path, p.Version, p.Description, p.Installed, p.AvailableVersion, p.MoreVersions))
                    .ToArray()));
        }
        catch
        {
            // A cache that couldn't be written just means the next open is slow again.
        }
    }

    /// <summary>Drop the cache. Used when the catalogue is known to be wrong and no better one is to hand.</summary>
    public void Clear()
    {
        try { if (File.Exists(paths.SdkCacheFile)) File.Delete(paths.SdkCacheFile); }
        catch { /* a stale cache is checked on read anyway */ }
    }

    static bool SameSdk(string? cached, string? current)
        => string.Equals(Normalise(cached), Normalise(current), StringComparison.OrdinalIgnoreCase);

    /// <summary>Empty and null both mean "no override", so they must compare equal.</summary>
    static string? Normalise(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : path.Trim();
}
