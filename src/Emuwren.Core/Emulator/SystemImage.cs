namespace Emuwren.Core.Emulator;

/// <summary>
/// A system image, as identified by its package path, with the facets an AVD's <c>config.ini</c> needs
/// pulled out. The path is the only thing the SDK gives us — everything below is dug out of it, the same
/// way <see cref="Sdk.SdkPackage"/> and <see cref="AvdInfo"/> already read variant and ABI out of a path.
/// </summary>
/// <param name="Path">The package path, no trailing slash: <c>system-images/android-36/google_apis/x86_64</c>.</param>
/// <param name="ApiLabel">The API level as written in the path — <c>36</c>, but also <c>CANARY</c>.</param>
/// <param name="Variant">The image flavour / <c>tag.id</c>: <c>default</c>, <c>google_apis</c>,
/// <c>google_apis_playstore</c>, <c>android-tv</c>, …</param>
/// <param name="Abi">The ABI: <c>x86_64</c>, <c>arm64-v8a</c>.</param>
public sealed record SystemImage(string Path, string ApiLabel, string Variant, string Abi)
{
    /// <summary>The <c>&lt;name&gt;.ini</c> target this image boots against, e.g. <c>android-36</c>.</summary>
    public string Target => "android-" + ApiLabel;

    /// <summary>
    /// The value <c>image.sysdir.1</c> takes — the path with a <b>trailing slash</b>, which the emulator
    /// writes and expects (a real config.ini has
    /// <c>image.sysdir.1=system-images/android-36/google_apis_playstore/x86_64/</c>).
    /// </summary>
    public string SysDir => Path + "/";

    /// <summary><c>hw.cpu.arch</c> — derived from the ABI, not the same string.</summary>
    public string CpuArch => Abi switch
    {
        "x86_64" => "x86_64",
        "x86" => "x86",
        "arm64-v8a" => "arm64",
        "armeabi-v7a" => "arm",
        _ => Abi,
    };

    /// <summary>A Play-enabled image behaves differently (no root) — <c>PlayStore.enabled</c>.</summary>
    public bool PlayStore => Variant.Contains("playstore", StringComparison.OrdinalIgnoreCase);

    /// <summary>The human label the emulator writes to <c>tag.display</c> for this variant.</summary>
    public string TagDisplay => Variant.ToLowerInvariant() switch
    {
        "default" => "Default Android System Image",
        "google_apis" => "Google APIs",
        "google_apis_playstore" => "Google Play",
        "google_apis_ps16k" => "Google APIs (16 KB pages)",
        "google_apis_playstore_ps16k" => "Google Play (16 KB pages)",
        "android-tv" => "Android TV",
        "google-tv" => "Google TV",
        "android-wear" => "Wear OS",
        "android-wear-cn" => "Wear OS for China",
        "android-automotive" => "Android Automotive",
        "android-automotive-playstore" => "Android Automotive with Google Play",
        "aosp_atd" => "AOSP ATD",
        "google_atd" => "Google APIs ATD",
        "desktop" => "Desktop",
        _ => Variant,
    };

    /// <summary>"API 36 · Google Play · x86_64" — for the picker.</summary>
    public string Display => $"API {ApiLabel} · {TagDisplay} · {Abi}";

    /// <summary>
    /// Parse an image from a package path, or null if it isn't one. Accepts the CLI's <c>/</c> separator and
    /// the older <c>sdkmanager</c> <c>;</c> spelling, and tolerates a trailing slash. Both real layouts have
    /// four segments: <c>system-images / android-&lt;api&gt; / &lt;variant&gt; / &lt;abi&gt;</c>.
    /// </summary>
    public static SystemImage? FromPath(string? path)
    {
        if (path is not { Length: > 0 }) return null;

        var parts = path.Replace(';', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length != 4) return null;
        if (!string.Equals(parts[0], "system-images", StringComparison.OrdinalIgnoreCase)) return null;

        const string prefix = "android-";
        if (!parts[1].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var api = parts[1][prefix.Length..];
        if (api.Length == 0) return null;

        return new SystemImage(
            Path: string.Join('/', parts),
            ApiLabel: api,
            Variant: parts[2],
            Abi: parts[3]);
    }
}
