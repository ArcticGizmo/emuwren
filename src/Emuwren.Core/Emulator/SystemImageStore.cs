namespace Emuwren.Core.Emulator;

/// <summary>
/// Finds the system images installed under the SDK root by reading the <c>system-images</c> tree
/// <b>directly off disk</b> — the same disk-is-authoritative approach <see cref="AvdStore"/> takes to the
/// AVD folder, and for the same reason: it's the authority, it's fast, and it works offline. The Android
/// CLI's <c>sdk list</c> would answer too, but it's slow, network-touching, and has the unreliable exit
/// codes the whole app routes around.
/// </summary>
/// <remarks>
/// The layout is fixed: <c>&lt;sdk&gt;/system-images/android-&lt;api&gt;/&lt;variant&gt;/&lt;abi&gt;/</c>. An
/// image is "installed" when that leaf directory holds a <c>source.properties</c> — every SDK package
/// writes one, and an empty or half-removed directory has none.
/// </remarks>
public sealed class SystemImageStore(Func<string?> sdkRoot)
{
    /// <summary>Every installed system image, newest API first, then by variant and ABI.</summary>
    public IReadOnlyList<SystemImage> List()
    {
        if (sdkRoot() is not { Length: > 0 } root) return [];

        var imagesRoot = Path.Combine(root, "system-images");
        if (!Directory.Exists(imagesRoot)) return [];

        var images = new List<SystemImage>();
        foreach (var apiDir in SafeDirs(imagesRoot))
        foreach (var variantDir in SafeDirs(apiDir))
        foreach (var abiDir in SafeDirs(variantDir))
        {
            if (!File.Exists(Path.Combine(abiDir, "source.properties"))) continue;

            // Build the package path from the folder names so it matches the CLI's spelling exactly.
            var relative = string.Join('/',
                "system-images",
                Path.GetFileName(apiDir),
                Path.GetFileName(variantDir),
                Path.GetFileName(abiDir));

            if (SystemImage.FromPath(relative) is { } image) images.Add(image);
        }

        return images
            .OrderBy(i => ApiOrder(i.ApiLabel).HasValue ? 1 : 0)          // codenames first — pre-release
            .ThenByDescending(i => ApiOrder(i.ApiLabel) ?? 0)
            .ThenBy(i => i.Variant, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Abi, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>The numeric API level for sorting, or null for a codename like <c>CANARY</c>.</summary>
    static double? ApiOrder(string label)
        => double.TryParse(label, System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    static IReadOnlyList<string> SafeDirs(string directory)
    {
        try { return Directory.GetDirectories(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
