using Emuwren.Core.Store;

namespace Emuwren.Core.Cli;

/// <summary>
/// The last <c>android info</c> result, on disk, keyed to the CLI executable it came from — so Home's checks
/// don't pay for the CLI's JRE launch on every load.
/// </summary>
/// <remarks>
/// <para>
/// <c>android info</c> is the one expensive check: <c>android.exe</c> is a launcher that spins up a bundled
/// JRE and loads a ~50 MB <c>main.jar</c>, ~1 second on this machine, and every other check is a handful of
/// filesystem and registry reads. Reading it once and remembering it turns a one-second page into an
/// instant one, which is exactly the "cache the last success and check it first" idea.
/// </para>
/// <para>
/// <b>The key is the executable's identity, not a timestamp.</b> The cache is valid only while the very same
/// <c>android.exe</c> — same path, same last-write time, same length — is what discovery resolves. A winget
/// update replaces the launcher (its signature moves) and misses the cache, which is correct. The one case
/// the signature can't see is a payload-only <c>android update</c> run from an <i>external</i> terminal,
/// which changes the reported version without touching the launcher; Emuwren's own update path refreshes the
/// cache itself (<see cref="AndroidCliService.Update"/>), and an external one self-heals on the next launcher
/// change. A slightly stale version string is the whole downside, and it never blocks anything.
/// </para>
/// <para>
/// <b>The SDK source is part of the key too</b> (<see cref="AndroidCliRunner.SdkSource"/>). The reported
/// <c>sdk:</c> path follows <c>ANDROID_HOME</c> and the override, neither of which touches the launcher, and
/// Home's setup flow probes that path to decide whether packages are installed — a stale one leaves the
/// install step unticked however many times it succeeds.
/// </para>
/// <para>Never throws: a cache that can't be read or written is a cache miss, and the check just runs live.</para>
/// </remarks>
public sealed class CliInfoCache(IEmuwrenPaths paths)
{
    /// <summary>Bumped when <see cref="Entry"/> changes shape, so an older file reads as absent.</summary>
    public const int CurrentVersion = 2;

    /// <param name="Version">Schema stamp.</param>
    /// <param name="ExePath">The executable this info came from.</param>
    /// <param name="ExeTicks">Its last-write time in UTC ticks — part of the freshness key.</param>
    /// <param name="ExeLength">Its length in bytes — part of the freshness key.</param>
    /// <param name="SdkSource">What the CLI resolved its SDK from — the rest of the freshness key.</param>
    /// <param name="SdkPath">Cached <c>android info</c> fields.</param>
    public sealed record Entry(
        int Version,
        string ExePath,
        long ExeTicks,
        long ExeLength,
        string SdkSource,
        string? SdkPath,
        string? CliVersion,
        string? LauncherVersion);

    /// <summary>The cached info for this exact executable and SDK source, or null when there's nothing usable
    /// cached.</summary>
    public AndroidCliInfo? Read(AndroidCliLocation location, string sdkSource)
    {
        if (location.ExecutablePath is not { Length: > 0 } exe) return null;
        if (Signature(exe) is not { } sig) return null;
        var (ticks, length) = sig;

        try
        {
            if (JsonFile.Read<Entry>(paths.CliInfoCacheFile) is not { } entry) return null;
            if (entry.Version != CurrentVersion) return null;
            if (!string.Equals(entry.ExePath, exe, StringComparison.OrdinalIgnoreCase)) return null;
            if (entry.ExeTicks != ticks || entry.ExeLength != length) return null;
            if (!string.Equals(entry.SdkSource, sdkSource, StringComparison.OrdinalIgnoreCase)) return null;

            return new AndroidCliInfo(entry.SdkPath, entry.CliVersion, entry.LauncherVersion);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Remember <paramref name="info"/> as the result for <paramref name="location"/>'s executable
    /// under <paramref name="sdkSource"/>.</summary>
    public void Write(AndroidCliLocation location, AndroidCliInfo info, string sdkSource)
    {
        if (location.ExecutablePath is not { Length: > 0 } exe) return;
        if (Signature(exe) is not { } sig) return;
        var (ticks, length) = sig;

        try
        {
            JsonFile.Write(paths.CliInfoCacheFile,
                new Entry(CurrentVersion, exe, ticks, length, sdkSource,
                    info.SdkPath, info.Version, info.LauncherVersion));
        }
        catch
        {
            // A cache that couldn't be written just means the next load pays for `android info` again.
        }
    }

    /// <summary>Drop the cache — used when the payload is known to have moved under the same launcher.</summary>
    public void Clear()
    {
        try { if (File.Exists(paths.CliInfoCacheFile)) File.Delete(paths.CliInfoCacheFile); }
        catch { /* a stale entry is re-validated on read anyway */ }
    }

    /// <summary>The executable's (last-write ticks, length), or null if it can't be stat'd.</summary>
    static (long Ticks, long Length)? Signature(string exePath)
    {
        try
        {
            var info = new FileInfo(exePath);
            return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
