namespace Emuwren.Core.Sdk;

/// <summary>
/// One row from <c>android sdk list</c>, with the facets a user actually browses by pulled out of the
/// package path.
///
/// The CLI gives three columns — path, version, description — and nothing else. There is no API-level
/// column, no category column, no ABI column: all of that is encoded in the path, and only for some
/// package kinds. <see cref="SdkPackageParser"/> does the extraction; this type just holds the result.
/// </summary>
/// <param name="Path">The package id as the CLI wants it back, e.g. <c>system-images/android-36/google_apis/x86_64</c>.</param>
/// <param name="Version">The version string, verbatim. <b>Not</b> semver — real values include
/// <c>37.0.0-rc.1</c> and <c>22.1.7171670</c>, so this is never parsed, only compared and displayed.</param>
/// <param name="Description">The CLI's own description, e.g. "Google APIs Intel x86_64 Atom System Image".</param>
/// <param name="Installed">Present in the <c>Installed packages:</c> section.</param>
/// <param name="AvailableVersion">The version offered in the <c>Available packages:</c> section, when the
/// package appears in both and the two differ — i.e. an update exists.</param>
/// <param name="MoreVersions">The <c>(+N)</c> marker the CLI appends to a version when N further versions
/// exist (seen on <c>ndk-bundle</c>: <c>22.1.7171670 (+13)</c>).</param>
public sealed record SdkPackage(
    string Path,
    string Version,
    string Description,
    bool Installed = false,
    string? AvailableVersion = null,
    int MoreVersions = 0)
{
    /// <summary>The leading path segment: <c>system-images</c>, <c>build-tools</c>, <c>platforms</c>, …</summary>
    public string Category { get; init; } = "";

    /// <summary>
    /// The API level as written in the path, for display and grouping — <c>"36"</c>, but also
    /// <c>"CANARY"</c>, <c>"UpsideDownCake"</c>, or <c>"36.1"</c>. Null for the categories that have no API
    /// level at all (build-tools, ndk, cmake, emulator, platform-tools…).
    /// </summary>
    public string? ApiLabel { get; init; }

    /// <summary>
    /// The numeric API level, when the label is a plain integer. Null for codenames, for dotted labels
    /// like <c>36.1</c>, and for packages with no API level at all. Use <see cref="ApiOrder"/> to sort;
    /// this is for the cases that genuinely need the number.
    /// </summary>
    public int? ApiLevel { get; init; }

    /// <summary>
    /// Sort key for the API level: <c>36</c> → 36.0, <c>36.1</c> → 36.1, <c>37.2-beta1</c> → 37.2, and
    /// null for a codename or no API level at all.
    ///
    /// Separate from <see cref="ApiLevel"/> because a real catalogue contains <c>platforms/android-36.1</c>,
    /// <c>37.0</c> and <c>37.2-beta1</c> alongside <c>platforms/android-CANARY</c>. Treating every
    /// non-integer label as "unsortable" put <c>36.1</c> above <c>CANARY</c> and scattered the 37.x
    /// releases alphabetically.
    /// </summary>
    public double? ApiOrder { get; init; }

    /// <summary>
    /// The API label carries a pre-release suffix, e.g. <c>37.2-beta1</c>. Sorted below the plain release
    /// of the same number.
    /// </summary>
    public bool ApiIsPreRelease { get; init; }

    /// <summary>
    /// A system image's flavour: <c>default</c>, <c>google_apis</c>, <c>google_apis_playstore</c>,
    /// <c>google_apis_ps16k</c>, … Null for everything else.
    /// </summary>
    public string? Variant { get; init; }

    /// <summary>A system image's ABI: <c>x86_64</c>, <c>arm64-v8a</c>. Null for everything else.</summary>
    public string? Abi { get; init; }

    /// <summary>
    /// The packages nothing else in Emuwren works without: <c>platform-tools</c>, which is where
    /// <c>adb</c> comes from, and <c>emulator</c>, which is the thing that runs an AVD.
    /// </summary>
    /// <remarks>
    /// Deliberately short. A platform and a system image are needed to run <i>a particular</i> device, but
    /// which ones depends on what you're building — whereas these two are needed whatever you're doing, and
    /// neither is obvious from a catalogue of six hundred rows. Marking more than that would dilute it to
    /// the point of meaning "probably useful", which the list can't act on.
    /// </remarks>
    public static readonly IReadOnlySet<string> EssentialPaths =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "platform-tools", "emulator" };

    /// <summary>One of the two packages every setup needs — see <see cref="EssentialPaths"/>.</summary>
    public bool IsEssential => EssentialPaths.Contains(Path);

    /// <summary>A newer version is on offer.</summary>
    public bool HasUpdate => AvailableVersion is { Length: > 0 };

    /// <summary>Installed, or available to install.</summary>
    public bool Available => !Installed;

    /// <summary>
    /// The last path segment, which is the most specific thing about the package — the ABI for a system
    /// image, the version for build-tools, the whole path for a bare package like <c>emulator</c>.
    /// </summary>
    public string LeafName => Path.Contains('/') ? Path[(Path.LastIndexOf('/') + 1)..] : Path;

    /// <summary>
    /// A display version: the installed one, plus what it could become, plus the "more versions exist"
    /// marker — so one line answers "what have I got and what could I have".
    /// </summary>
    public string VersionDisplay
    {
        get
        {
            var text = Version;
            if (HasUpdate) text += $" → {AvailableVersion}";
            if (MoreVersions > 0) text += $" (+{MoreVersions} more)";
            return text;
        }
    }
}
