using Emuwren.Core.Sdk;

namespace Emuwren.Core.Setup;

/// <summary>
/// The starter packages Emuwren recommends for a chosen API level, worked out from the SDK catalogue: the
/// <c>google_apis</c> / <c>x86_64</c> system image (the one an emulator on a Windows PC actually boots), the
/// matching platform, and the newest build-tools — enough to create a device and build against it.
/// </summary>
/// <remarks>
/// Pure over an <see cref="SdkCatalog"/> so it's testable against the committed 608-line fixture. The image
/// variant and ABI are fixed rather than offered: on x86-64 Windows, <c>google_apis</c> / <c>x86_64</c> is
/// the sensible default, and the point of this step is to get someone started without making them choose
/// between 311 images. The full SDK page is there for anything else once they're set up.
/// </remarks>
public static class RecommendedImage
{
    public const string Variant = "google_apis";
    public const string Abi = "x86_64";

    /// <summary>
    /// The API levels a starter image can be installed for, newest first — every level that offers a
    /// <c>google_apis</c> / <c>x86_64</c> image in the catalogue. Codenames (pre-release) lead the numbers,
    /// matching the ordering everywhere else.
    /// </summary>
    public static IReadOnlyList<string> AvailableApiLevels(SdkCatalog catalog)
        => catalog.Packages
            .Where(IsStarterImage)
            .Where(p => p.ApiLabel is { Length: > 0 })
            .Select(p => (Label: p.ApiLabel!, p.ApiOrder, p.ApiIsPreRelease))
            .Distinct()
            .OrderBy(x => x.ApiOrder.HasValue ? 1 : 0)          // codenames first — they're pre-release
            .ThenByDescending(x => x.ApiOrder ?? 0)
            .ThenBy(x => x.ApiIsPreRelease)
            .ThenBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Label)
            .ToArray();

    /// <summary>
    /// The packages to install for <paramref name="apiLabel"/>: the starter system image, the matching
    /// platform, and the newest build-tools. Any that the catalogue doesn't list are left out rather than
    /// invented — installing a package that isn't there just fails.
    /// </summary>
    public static RecommendedPackages PackagesFor(SdkCatalog catalog, string apiLabel)
    {
        var image = catalog.Packages
            .FirstOrDefault(p => IsStarterImage(p) &&
                string.Equals(p.ApiLabel, apiLabel, StringComparison.OrdinalIgnoreCase))?.Path;

        var platform = catalog.Packages
            .FirstOrDefault(p => string.Equals(p.Category, "platforms", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.ApiLabel, apiLabel, StringComparison.OrdinalIgnoreCase))?.Path;

        var buildTools = catalog.Packages
            .Where(p => string.Equals(p.Category, "build-tools", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => VersionKey(p.Version))
            .FirstOrDefault()?.Path;

        return new RecommendedPackages(image, platform, buildTools);
    }

    static bool IsStarterImage(SdkPackage p)
        => string.Equals(p.Category, "system-images", StringComparison.OrdinalIgnoreCase)
        && string.Equals(p.Variant, Variant, StringComparison.OrdinalIgnoreCase)
        && string.Equals(p.Abi, Abi, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A sort key for a build-tools version so "newest" means newest. Versions aren't semver (§1.4 of the
    /// plan), so this parses the leading numeric dotted components (<c>36.0.0</c> above <c>35.0.0</c>) and,
    /// on an equal number, ranks a plain release above a pre-release (<c>36.0.0</c> above <c>36.0.0-rc1</c>).
    /// </summary>
    static (int Major, int Minor, int Patch, bool Stable) VersionKey(string version)
    {
        var stable = !version.Contains('-') && !version.Contains("rc", StringComparison.OrdinalIgnoreCase);
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return (Leading(parts, 0), Leading(parts, 1), Leading(parts, 2), stable);
    }

    static int Leading(string[] parts, int index)
    {
        if (index >= parts.Length) return 0;
        var digits = new string(parts[index].TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var value) ? value : 0;
    }
}

/// <summary>The starter packages for one API level. Any field is null when the catalogue doesn't offer it.</summary>
/// <param name="SystemImage">e.g. <c>system-images/android-36/google_apis/x86_64</c>.</param>
/// <param name="Platform">e.g. <c>platforms/android-36</c>.</param>
/// <param name="BuildTools">The newest build-tools, e.g. <c>build-tools/35.0.0</c>.</param>
public sealed record RecommendedPackages(string? SystemImage, string? Platform, string? BuildTools)
{
    /// <summary>The packages to install, in a sensible order, skipping any the catalogue didn't have.</summary>
    public IReadOnlyList<string> All =>
        new[] { SystemImage, Platform, BuildTools }.Where(p => p is { Length: > 0 }).Select(p => p!).ToArray();

    /// <summary>True when there's at least the system image to install.</summary>
    public bool Any => All.Count > 0;
}
