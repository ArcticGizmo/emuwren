using System.Globalization;

namespace Emuwren.Core.Emulator;

/// <summary>
/// One curated form factor — the hardware half of a new AVD, independent of which system image runs on it.
/// </summary>
/// <remarks>
/// Emuwren synthesises AVDs itself rather than leaning on <c>avdmanager</c> (not installed) or
/// <c>android emulator create</c> (profile-only, six generic profiles). The seed keys below mirror what a
/// real <c>emulator create</c> writes — the captured <c>medium_phone</c> config.ini is the reference — so a
/// synthesised device boots the same way. Deliberately <b>no</b> <c>hw.device.hash2</c>: that's a checksum
/// of a registered device definition, cosmetic to Android Studio, and the emulator boots from the raw
/// <c>hw.*</c> keys regardless. <c>hw.device.name</c> is set for display only.
/// </remarks>
/// <param name="Id">The device id written to <c>hw.device.name</c>, e.g. <c>medium_phone</c>.</param>
/// <param name="DisplayName">What the picker shows, e.g. "Phone · Medium".</param>
/// <param name="Category">Grouping for the picker: Phone, Tablet, Foldable, Wear, TV, Desktop.</param>
/// <param name="Width"><c>hw.lcd.width</c>.</param>
/// <param name="Height"><c>hw.lcd.height</c>.</param>
/// <param name="Density"><c>hw.lcd.density</c>.</param>
/// <param name="RamMb">Default <c>hw.ramSize</c> (the create form can override it).</param>
/// <param name="HeapMb">Default <c>vm.heapSize</c>.</param>
/// <param name="Cores">Default <c>hw.cpu.ncore</c>.</param>
/// <param name="Overrides">Form-factor-specific config keys layered over the shared base.</param>
public sealed record DeviceProfile(
    string Id,
    string DisplayName,
    string Category,
    int Width,
    int Height,
    int Density,
    int RamMb,
    int HeapMb,
    int Cores,
    IReadOnlyDictionary<string, string> Overrides)
{
    /// <summary>"1080 × 2400 · 420 dpi" — for the picker.</summary>
    public string ScreenSummary => $"{Width} × {Height} · {Density} dpi";

    /// <summary>
    /// The config.ini keys this profile contributes: a shared base, the screen and resource values, then
    /// the form-factor overrides. The image facets, the name, and any user overrides are layered on top of
    /// this by <see cref="AvdStore.Create"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> Seed()
    {
        var config = new Dictionary<string, string>(Base, StringComparer.Ordinal)
        {
            [AvdHardware.WidthKey] = Str(Width),
            [AvdHardware.HeightKey] = Str(Height),
            [AvdHardware.DensityKey] = Str(Density),
            [AvdHardware.RamKey] = Str(RamMb),
            [AvdHardware.HeapKey] = Str(HeapMb),
            [AvdHardware.CoresKey] = Str(Cores),
            ["hw.device.name"] = Id,
        };

        foreach (var (key, value) in Overrides) config[key] = value;
        return config;
    }

    static string Str(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Keys common to every form factor, from the captured real config.ini. Anything a specific device
    /// disagrees with (orientation, keyboard, cameras, sensors) is replaced by its <see cref="Overrides"/>.
    /// </summary>
    static readonly IReadOnlyDictionary<string, string> Base = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["hw.device.manufacturer"] = "Generic",
        ["hw.accelerometer"] = "yes",
        ["hw.audioInput"] = "yes",
        ["hw.battery"] = "yes",
        ["hw.camera.back"] = "virtualscene",
        ["hw.camera.front"] = "emulated",
        ["hw.dPad"] = "no",
        ["hw.gps"] = "yes",
        ["hw.gpu.enabled"] = "yes",
        [AvdHardware.GpuModeKey] = "auto",
        ["hw.gyroscope"] = "yes",
        ["hw.initialOrientation"] = "portrait",
        ["hw.keyboard"] = "yes",
        ["hw.mainKeys"] = "no",
        ["hw.sdCard"] = "yes",
        ["hw.sensors.light"] = "yes",
        ["hw.sensors.magnetic_field"] = "yes",
        ["hw.sensors.orientation"] = "yes",
        ["hw.sensors.pressure"] = "yes",
        ["hw.sensors.proximity"] = "yes",
        ["hw.trackBall"] = "no",
        ["hw.arc"] = "false",
        ["disk.dataPartition.size"] = "6G",
        [AvdHardware.ColdBootKey] = "no",
        ["runtime.network.latency"] = "none",
        ["runtime.network.speed"] = "full",
        ["sdcard.size"] = "512M",
        ["showDeviceFrame"] = "yes",
        ["skin.dynamic"] = "yes",
    };
}
