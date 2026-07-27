using System.Text.RegularExpressions;

namespace Emuwren.Core.Sdk;

/// <summary>Thrown when <c>android sdk list</c> output can't be made sense of at all.</summary>
public sealed class SdkListUnreadableException(string message) : Exception(message);

/// <summary>
/// Turns <c>android sdk list [--all]</c> output into <see cref="SdkPackage"/>s.
///
/// The format is two optional sections of whitespace-aligned three-column rows:
///
/// <code>
/// Installed packages:
///   build-tools/35.0.0                            35.0.0    Android SDK Build-Tools 35
///   system-images/android-36/google_apis/x86_64   7.0.0     Google APIs Intel x86_64 Atom System Image
/// Available packages:
///   add-ons/addon-google_apis-google-10           2.0.0     Google APIs
/// </code>
///
/// Columns are separated by runs of <b>two or more</b> spaces. That rule is load-bearing rather than
/// convenient: <c>ndk-bundle</c>'s version reads <c>22.1.7171670 (+13)</c> — a single space — so splitting
/// on any whitespace would mistake the <c>(+13)</c> marker for the description column and shift everything
/// along by one.
/// </summary>
public static class SdkPackageParser
{
    const string InstalledHeader = "Installed packages:";
    const string AvailableHeader = "Available packages:";

    /// <summary>Splits a row into its three columns on runs of 2+ spaces.</summary>
    static readonly Regex ColumnSplit = new(@"\s{2,}", RegexOptions.Compiled);

    /// <summary>The <c>(+13)</c> suffix meaning "13 further versions exist".</summary>
    static readonly Regex MoreVersions = new(@"^(?<version>.*?)\s*\(\+(?<count>\d+)\)$", RegexOptions.Compiled);

    // Path shapes that carry an API level. Anchored, so a lookalike elsewhere in the path can't match.
    static readonly Regex PlatformPath = new(@"^platforms/android-(?<api>.+)$", RegexOptions.Compiled);
    static readonly Regex SourcesPath = new(@"^sources/android-(?<api>.+)$", RegexOptions.Compiled);
    static readonly Regex SystemImagePath = new(
        @"^system-images/android-(?<api>[^/]+)/(?<variant>[^/]+)/(?<abi>[^/]+)$", RegexOptions.Compiled);
    static readonly Regex AddOnPath = new(@"^add-ons/addon-.*-(?<api>\d+)$", RegexOptions.Compiled);

    /// <summary>
    /// Parse the whole listing. Installed and available rows are merged: a package in both sections
    /// becomes one installed <see cref="SdkPackage"/> carrying an <see cref="SdkPackage.AvailableVersion"/>
    /// when the versions differ, so the UI has a single row per package rather than two.
    /// </summary>
    /// <exception cref="SdkListUnreadableException">
    /// Neither section header was present. That means the output isn't a package listing at all — the CLI
    /// changed its format, or printed an error we didn't recognise. Failing loudly matters here: returning
    /// an empty list would render as "you have no packages", which is a lie the user might act on.
    /// </exception>
    public static IReadOnlyList<SdkPackage> Parse(IEnumerable<string> lines)
    {
        var installed = new Dictionary<string, SdkPackage>(StringComparer.OrdinalIgnoreCase);
        var available = new Dictionary<string, SdkPackage>(StringComparer.OrdinalIgnoreCase);
        var sawHeader = false;
        var target = available;   // rows before any header are treated as available

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;

            if (line.Trim().Equals(InstalledHeader, StringComparison.OrdinalIgnoreCase))
            {
                target = installed;
                sawHeader = true;
                continue;
            }
            if (line.Trim().Equals(AvailableHeader, StringComparison.OrdinalIgnoreCase))
            {
                target = available;
                sawHeader = true;
                continue;
            }

            // Rows are indented; anything flush-left that isn't a known header is a message, not a package.
            if (!char.IsWhiteSpace(line[0])) continue;

            if (ParseRow(line) is { } package)
                // The listing can repeat a package (e.g. `emulator` appears in both sections of --all);
                // last one wins within a section, which is the same package anyway.
                target[package.Path] = package;
        }

        if (!sawHeader)
            throw new SdkListUnreadableException(
                "Couldn't make sense of the Android CLI's package list — it didn't contain either " +
                $"“{InstalledHeader}” or “{AvailableHeader}”. The CLI's output format may have changed.");

        return Merge(installed, available);
    }

    /// <summary>Parse one indented three-column row, or null if it doesn't look like one.</summary>
    public static SdkPackage? ParseRow(string line)
    {
        var columns = ColumnSplit.Split(line.Trim());
        if (columns.Length < 2) return null;

        var path = columns[0];
        if (path.Length == 0) return null;

        var version = columns[1];
        // Columns 3+ rejoined: a description can itself contain a double space after alignment padding
        // is stripped, and losing part of it would be worse than an odd space.
        var description = columns.Length > 2 ? string.Join("  ", columns[2..]).Trim() : "";

        var more = 0;
        if (MoreVersions.Match(version) is { Success: true } marker)
        {
            version = marker.Groups["version"].Value;
            more = int.Parse(marker.Groups["count"].Value);
        }

        return Describe(new SdkPackage(path, version, description, MoreVersions: more));
    }

    /// <summary>Fill in the facets encoded in the package's path.</summary>
    public static SdkPackage Describe(SdkPackage package)
    {
        var path = package.Path;
        var category = path.Contains('/') ? path[..path.IndexOf('/')] : path;

        string? api = null, variant = null, abi = null;

        if (SystemImagePath.Match(path) is { Success: true } image)
        {
            api = image.Groups["api"].Value;
            variant = image.Groups["variant"].Value;
            abi = image.Groups["abi"].Value;
        }
        else if (PlatformPath.Match(path) is { Success: true } platform)
        {
            api = platform.Groups["api"].Value;
        }
        else if (SourcesPath.Match(path) is { Success: true } sources)
        {
            api = sources.Groups["api"].Value;
        }
        else if (AddOnPath.Match(path) is { Success: true } addOn)
        {
            api = addOn.Groups["api"].Value;
        }

        var (order, preRelease) = ApiOrderOf(api);

        return package with
        {
            Category = category,
            ApiLabel = api,
            // Only a plain integer becomes a numeric level; "36.1" and "CANARY" do not. Sorting uses
            // ApiOrder instead, which understands the dotted ones.
            ApiLevel = api is not null && int.TryParse(api, out var level) ? level : null,
            ApiOrder = order,
            ApiIsPreRelease = preRelease,
            Variant = variant,
            Abi = abi,
        };
    }

    /// <summary>The leading <c>major[.minor]</c> of an API label, and whether a suffix follows it.</summary>
    static readonly Regex ApiNumber = new(
        @"^(?<number>\d+(?:\.\d+)?)(?<suffix>.*)$", RegexOptions.Compiled);

    /// <summary>
    /// Turn an API label into a sort key. A codename yields null (they're pre-release, and sort above
    /// every number); a dotted or suffixed label yields its numeric prefix, so <c>37.2-beta1</c> sits with
    /// the other 37s rather than being sorted as a word.
    /// </summary>
    static (double? Order, bool PreRelease) ApiOrderOf(string? label)
    {
        if (label is not { Length: > 0 }) return (null, false);
        if (ApiNumber.Match(label) is not { Success: true } m) return (null, false);
        if (!double.TryParse(m.Groups["number"].Value,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number))
            return (null, false);

        return (number, m.Groups["suffix"].Value.Length > 0);
    }

    /// <summary>
    /// Combine the two sections into one row per package. Installed wins; if the available section offers a
    /// different version, that's an update.
    /// </summary>
    static IReadOnlyList<SdkPackage> Merge(
        Dictionary<string, SdkPackage> installed,
        Dictionary<string, SdkPackage> available)
    {
        var merged = new List<SdkPackage>(installed.Count + available.Count);

        foreach (var (path, package) in installed)
        {
            var newer = available.TryGetValue(path, out var offer) &&
                        !string.Equals(offer.Version, package.Version, StringComparison.OrdinalIgnoreCase)
                ? offer.Version
                : null;

            merged.Add(package with
            {
                Installed = true,
                AvailableVersion = newer,
                // The "+N more versions" marker can be on either row; the available one is more informative.
                MoreVersions = Math.Max(package.MoreVersions, offer?.MoreVersions ?? 0),
            });
        }

        foreach (var (path, package) in available)
            if (!installed.ContainsKey(path))
                merged.Add(package);

        return merged;
    }
}
