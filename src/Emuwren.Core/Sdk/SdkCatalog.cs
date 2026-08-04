namespace Emuwren.Core.Sdk;

/// <summary>Which packages a query wants to see.</summary>
public enum SdkFilter
{
    /// <summary>Everything.</summary>
    All,

    /// <summary>Only what's on disk.</summary>
    Installed,

    /// <summary>Only what isn't installed yet.</summary>
    NotInstalled,

    /// <summary>Only installed packages with a newer version on offer.</summary>
    Updatable,
}

/// <summary>
/// A group of packages sharing a category and (where there is one) an API level — one collapsible
/// section in the UI.
/// </summary>
/// <param name="Category">e.g. <c>system-images</c>.</param>
/// <param name="ApiLabel">e.g. <c>36</c> or <c>CANARY</c>; null for categories with no API level.</param>
/// <param name="Packages">The group's packages, sorted.</param>
public sealed record SdkGroup(string Category, string? ApiLabel, IReadOnlyList<SdkPackage> Packages)
{
    /// <summary>Heading for the group, e.g. "system-images · API 36" or "build-tools".</summary>
    public string Title => ApiLabel is { Length: > 0 } api
        ? $"{Category} · API {api}"
        : Category;

    public int InstalledCount => Packages.Count(p => p.Installed);
    public int UpdatableCount => Packages.Count(p => p.HasUpdate);

    /// <summary>"3 of 12 installed" — enough to decide whether to expand the group.</summary>
    public string Summary
    {
        get
        {
            var text = $"{InstalledCount} of {Packages.Count} installed";
            if (UpdatableCount > 0) text += $", {UpdatableCount} updatable";
            return text;
        }
    }
}

/// <summary>
/// The parsed package list, plus the grouping, sorting, and searching the SDK page needs. Pure and
/// UI-free: the page holds one of these and asks it questions.
/// </summary>
/// <remarks>
/// A stock catalogue is ~600 packages, 311 of them system images, so an ungrouped flat list is
/// unusable. Grouping is by category then API level — which is the only structure the CLI's output
/// carries, and it's carried in the package paths rather than in any column.
/// </remarks>
public sealed class SdkCatalog(IReadOnlyList<SdkPackage> packages)
{
    public IReadOnlyList<SdkPackage> Packages { get; } = packages;

    public int InstalledCount => Packages.Count(p => p.Installed);
    public int UpdatableCount => Packages.Count(p => p.HasUpdate);

    /// <summary>Every category present, in display order.</summary>
    public IReadOnlyList<string> Categories =>
        Packages.Select(p => p.Category).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(CategoryRank).ThenBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>Every API label present, newest first (codenames before numbers).</summary>
    public IReadOnlyList<string> ApiLabels => ApiLabelsIn(Packages);

    /// <summary>
    /// The API labels that actually have a system image, newest first — what the "define an emulator"
    /// dropdown offers, since defining picks a system image. A subset of <see cref="ApiLabels"/> (which also
    /// counts platforms and sources).
    /// </summary>
    public IReadOnlyList<string> SystemImageApiLabels =>
        ApiLabelsIn(Packages.Where(p => string.Equals(p.Category, "system-images", StringComparison.OrdinalIgnoreCase)));

    static IReadOnlyList<string> ApiLabelsIn(IEnumerable<SdkPackage> packages) =>
        packages.Where(p => p.ApiLabel is { Length: > 0 })
            .Select(p => (Label: p.ApiLabel!, p.ApiOrder, p.ApiIsPreRelease))
            .Distinct()
            .OrderBy(x => x.ApiOrder.HasValue ? 1 : 0)          // codenames first — they're pre-release
            .ThenByDescending(x => x.ApiOrder ?? 0)
            .ThenBy(x => x.ApiIsPreRelease)                     // 37.2 before 37.2-beta1
            .ThenBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Label)
            .ToArray();

    /// <summary>
    /// Packages matching a query. <paramref name="search"/> is matched case-insensitively against the
    /// path and the description; every term must appear somewhere, so "36 playstore" narrows rather than
    /// widens.
    /// </summary>
    public IReadOnlyList<SdkPackage> Find(
        string? search = null,
        SdkFilter filter = SdkFilter.All,
        string? category = null,
        string? apiLabel = null)
    {
        var terms = (search ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return Packages
            .Where(p => filter switch
            {
                SdkFilter.Installed => p.Installed,
                SdkFilter.NotInstalled => !p.Installed,
                SdkFilter.Updatable => p.HasUpdate,
                _ => true,
            })
            .Where(p => category is null || string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase))
            .Where(p => apiLabel is null || string.Equals(p.ApiLabel, apiLabel, StringComparison.OrdinalIgnoreCase))
            .Where(p => terms.All(term => Matches(p, term)))
            .OrderBy(p => CategoryRank(p.Category))
            .ThenBy(p => p.Category, StringComparer.OrdinalIgnoreCase)
            // Codenames (no numeric order) lead, then newest API downwards, with a pre-release sitting
            // just below the plain release of the same number.
            .ThenBy(p => p.ApiOrder.HasValue ? 1 : 0)
            .ThenByDescending(p => p.ApiOrder ?? 0)
            .ThenBy(p => p.ApiIsPreRelease)
            .ThenBy(p => p.ApiLabel ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// The results of <see cref="Find"/>, gathered into groups. Groups keep the sort order of the
    /// packages they came from, so the newest API level leads.
    /// </summary>
    public IReadOnlyList<SdkGroup> Grouped(
        string? search = null,
        SdkFilter filter = SdkFilter.All,
        string? category = null,
        string? apiLabel = null)
        => Find(search, filter, category, apiLabel)
            .GroupBy(p => (p.Category, ApiLabel: SplitByApi(p.Category) ? p.ApiLabel : null))
            .Select(g => new SdkGroup(g.Key.Category, g.Key.ApiLabel, g.ToArray()))
            .ToArray();

    /// <summary>
    /// Should this category be split into one group per API level?
    ///
    /// Only when a single API level actually holds several packages. <c>platforms</c> and <c>sources</c>
    /// are one-package-per-API by nature, so splitting them produces 52 headers above 52 single rows —
    /// pure noise, and it pushes everything else off the screen. <c>system-images</c> is the opposite: 311
    /// packages across ~40 levels, and unusable without the split.
    ///
    /// Decided from the <b>whole</b> catalogue rather than the filtered results, so the shape of the list
    /// stays put as the user types instead of reorganising itself mid-search.
    /// </summary>
    bool SplitByApi(string category)
    {
        if (_splitByApi.TryGetValue(category, out var cached)) return cached;

        var inCategory = Packages.Where(p => string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase)).ToArray();
        var levels = inCategory.Select(p => p.ApiLabel).Distinct().Count();

        // No API levels at all → nothing to split on. Otherwise split only if it buys grouping.
        var split = inCategory.Any(p => p.ApiLabel is { Length: > 0 }) && inCategory.Length > levels;

        _splitByApi[category] = split;
        return split;
    }

    readonly Dictionary<string, bool> _splitByApi = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The separator the older <c>sdkmanager</c> wrote package ids with —
    /// <c>system-images;android-36;google_apis;x86_64</c> — where the Android CLI writes <c>/</c>.
    /// </summary>
    public const char LegacySeparator = ';';

    /// <summary>
    /// Does <paramref name="term"/> appear in the package's path or description?
    /// </summary>
    /// <remarks>
    /// An id written with the old <c>;</c> separator matches the new <c>/</c> one, so an id pasted from an
    /// existing script, a CI config, or the CLI's own download output — which still prints semicolons —
    /// finds the package instead of nothing. Both spellings are tried rather than the term being rewritten
    /// outright, so a literal <c>;</c> in a description still matches itself.
    /// </remarks>
    static bool Matches(SdkPackage package, string term)
    {
        if (Contains(package, term)) return true;

        // Only worth a second pass when the term actually uses the old separator.
        return term.Contains(LegacySeparator) && Contains(package, term.Replace(LegacySeparator, '/'));
    }

    static bool Contains(SdkPackage package, string term)
        => package.Path.Contains(term, StringComparison.OrdinalIgnoreCase)
        || package.Description.Contains(term, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Display order for categories: the ones a user reaches for first, then the rest alphabetically.
    /// Alphabetical alone would open the list on <c>add-ons</c> — 24 packages for Android 3 to 24 that
    /// almost nobody wants — and bury <c>platforms</c> in the middle.
    ///
    /// <c>platform-tools</c> and <c>emulator</c> lead, ahead of <c>platforms</c>: they're the two packages
    /// nothing works without (see <see cref="SdkPackage.EssentialPaths"/>), they're one row each, and a
    /// user who has just installed the CLI needs them before anything below. Buried at ranks three and
    /// four they sat under 311 system images, which is a strange place to keep the thing that provides adb.
    /// </summary>
    static int CategoryRank(string category) => category.ToLowerInvariant() switch
    {
        "platform-tools" => 0,
        "emulator" => 1,
        "platforms" => 2,
        "system-images" => 3,
        "build-tools" => 4,
        "cmdline-tools" => 5,
        "sources" => 6,
        "ndk" => 7,
        "cmake" => 8,
        _ => 9,
    };
}
