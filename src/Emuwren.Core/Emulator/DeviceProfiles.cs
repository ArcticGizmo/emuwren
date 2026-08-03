namespace Emuwren.Core.Emulator;

/// <summary>
/// The curated form factors offered when creating an AVD — the useful cases without depending on an
/// external device catalogue (there is no <c>avdmanager</c> here to ask). Screen sizes and densities track
/// real devices; the sensor/keyboard/camera differences between a phone, a watch, a TV and a desktop are
/// what the per-profile overrides carry.
/// </summary>
public static class DeviceProfiles
{
    public const string Phone = "Phone";
    public const string Tablet = "Tablet";
    public const string Foldable = "Foldable";
    public const string Wear = "Wear";
    public const string Tv = "TV";
    public const string Desktop = "Desktop";

    /// <summary>The profile with this id, or null.</summary>
    public static DeviceProfile? ById(string? id)
        => id is { Length: > 0 }
            ? All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
            : null;

    static readonly IReadOnlyDictionary<string, string> NoOverrides =
        new Dictionary<string, string>(StringComparer.Ordinal);

    static readonly IReadOnlyDictionary<string, string> Landscape =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["hw.initialOrientation"] = "landscape" };

    /// <summary>A watch: no hardware keyboard, no cameras, round frame, landscape not meaningful.</summary>
    static readonly IReadOnlyDictionary<string, string> WearKeys =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["hw.keyboard"] = "no",
            ["hw.camera.back"] = "none",
            ["hw.camera.front"] = "none",
            ["hw.mainKeys"] = "yes",
        };

    /// <summary>A TV: landscape, a D-pad, no touch/sensors/cameras, no GPS.</summary>
    static readonly IReadOnlyDictionary<string, string> TvKeys =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["hw.initialOrientation"] = "landscape",
            ["hw.dPad"] = "yes",
            ["hw.keyboard"] = "yes",
            ["hw.mainKeys"] = "yes",
            ["hw.camera.back"] = "none",
            ["hw.camera.front"] = "none",
            ["hw.gps"] = "no",
            ["hw.accelerometer"] = "no",
            ["hw.gyroscope"] = "no",
            ["hw.sensors.light"] = "no",
            ["hw.sensors.magnetic_field"] = "no",
            ["hw.sensors.orientation"] = "no",
            ["hw.sensors.pressure"] = "no",
            ["hw.sensors.proximity"] = "no",
        };

    /// <summary>A desktop: landscape, keyboard, no sensors/cameras/GPS.</summary>
    static readonly IReadOnlyDictionary<string, string> DesktopKeys =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["hw.initialOrientation"] = "landscape",
            ["hw.keyboard"] = "yes",
            ["hw.camera.back"] = "none",
            ["hw.camera.front"] = "none",
            ["hw.gps"] = "no",
            ["hw.accelerometer"] = "no",
            ["hw.gyroscope"] = "no",
            ["hw.sensors.light"] = "no",
            ["hw.sensors.magnetic_field"] = "no",
            ["hw.sensors.orientation"] = "no",
            ["hw.sensors.pressure"] = "no",
            ["hw.sensors.proximity"] = "no",
            ["hw.arc"] = "true",
        };

    /// <summary>
    /// Every profile, in the order the picker shows them. Declared last on purpose: static field
    /// initializers run in textual order, so the override dictionaries above must exist before this list
    /// captures them — otherwise each profile would seed a null override set.
    /// </summary>
    public static readonly IReadOnlyList<DeviceProfile> All =
    [
        new("small_phone", "Phone · Small", Phone, 720, 1280, 320, 1536, 192, 4, NoOverrides),
        new("medium_phone", "Phone · Medium", Phone, 1080, 2400, 420, 2048, 256, 4, NoOverrides),
        new("large_phone", "Phone · Large", Phone, 1440, 3120, 560, 3072, 512, 4, NoOverrides),
        new("medium_tablet", "Tablet", Tablet, 1600, 2560, 320, 4096, 512, 4, Landscape),
        new("foldable", "Foldable", Foldable, 2208, 1840, 420, 4096, 512, 4, NoOverrides),
        new("wear_round", "Wear · Round", Wear, 454, 454, 320, 1024, 128, 2, WearKeys),
        new("tv_1080p", "TV · 1080p", Tv, 1920, 1080, 213, 2048, 256, 4, TvKeys),
        new("desktop", "Desktop", Desktop, 1920, 1080, 160, 4096, 512, 4, DesktopKeys),
    ];
}
