using System.Globalization;

namespace Emuwren.Core.Emulator;

/// <summary>
/// The hardware settings Emuwren lets you change, mapped to their <c>config.ini</c> keys. Everything else
/// in that file (cameras, sensors, the SD card, the device hash) is left alone — see <see cref="IniFile"/>.
/// </summary>
/// <param name="RamMb"><c>hw.ramSize</c>, in MB.</param>
/// <param name="HeapMb"><c>vm.heapSize</c>, the Dalvik/ART heap, in MB.</param>
/// <param name="Cores"><c>hw.cpu.ncore</c>.</param>
/// <param name="ScreenWidth"><c>hw.lcd.width</c>, in pixels.</param>
/// <param name="ScreenHeight"><c>hw.lcd.height</c>, in pixels.</param>
/// <param name="Density"><c>hw.lcd.density</c>, in dpi.</param>
/// <param name="GpuMode"><c>hw.gpu.mode</c> — <c>auto</c>, <c>host</c>, <c>swiftshader_indirect</c>, ….</param>
/// <param name="ColdBoot"><c>fastboot.forceColdBoot</c> — boot from scratch instead of a snapshot.</param>
public sealed record AvdHardware(
    int? RamMb,
    int? HeapMb,
    int? Cores,
    int? ScreenWidth,
    int? ScreenHeight,
    int? Density,
    string? GpuMode,
    bool ColdBoot)
{
    public const string RamKey = "hw.ramSize";
    public const string HeapKey = "vm.heapSize";
    public const string CoresKey = "hw.cpu.ncore";
    public const string WidthKey = "hw.lcd.width";
    public const string HeightKey = "hw.lcd.height";
    public const string DensityKey = "hw.lcd.density";
    public const string GpuModeKey = "hw.gpu.mode";
    public const string ColdBootKey = "fastboot.forceColdBoot";

    /// <summary>The GPU modes the emulator accepts, in the order they're worth trying.</summary>
    public static readonly IReadOnlyList<string> GpuModes =
        ["auto", "host", "swiftshader_indirect", "angle_indirect", "guest", "off"];

    /// <summary>Read the settings out of a config file.</summary>
    public static AvdHardware From(IniFile config) => new(
        RamMb: Int(config, RamKey),
        HeapMb: Int(config, HeapKey),
        Cores: Int(config, CoresKey),
        ScreenWidth: Int(config, WidthKey),
        ScreenHeight: Int(config, HeightKey),
        Density: Int(config, DensityKey),
        GpuMode: config.Get(GpuModeKey),
        ColdBoot: Yes(config.Get(ColdBootKey)));

    /// <summary>
    /// Write the settings into a config file, touching only these keys. A null value leaves the key exactly
    /// as it was rather than deleting it — "I'm not changing this" and "remove this" are different
    /// intentions, and deleting a key the emulator expects would change how the AVD boots.
    /// </summary>
    public void ApplyTo(IniFile config)
    {
        SetIf(config, RamKey, RamMb);
        SetIf(config, HeapKey, HeapMb);
        SetIf(config, CoresKey, Cores);
        SetIf(config, WidthKey, ScreenWidth);
        SetIf(config, HeightKey, ScreenHeight);
        SetIf(config, DensityKey, Density);
        if (GpuMode is { Length: > 0 }) config.Set(GpuModeKey, GpuMode);
        config.Set(ColdBootKey, ColdBoot ? "yes" : "no");
    }

    /// <summary>
    /// The config.ini keys and values this hardware sets, as a dictionary — the same keys
    /// <see cref="ApplyTo"/> would write, extracted for callers that build a config from scratch (a project
    /// AVD materialised from a recipe). Only the keys with a value are present, mirroring <see cref="ApplyTo"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToConfigKeys()
    {
        var ini = IniFile.Empty();
        ApplyTo(ini);
        return ini.Keys.ToDictionary(k => k, k => ini.Get(k) ?? "", StringComparer.Ordinal);
    }

    /// <summary>
    /// Throws with a user-facing message if a value can't work. The bounds are sanity checks, not the
    /// emulator's real limits — the point is to catch a slipped digit before it produces an AVD that
    /// won't boot and gives no clue why.
    /// </summary>
    public void Validate()
    {
        Check(RamMb, 512, 65_536, "RAM", "MB");
        Check(HeapMb, 16, 8_192, "the VM heap", "MB");
        Check(Cores, 1, 64, "the core count", "");
        Check(ScreenWidth, 200, 8_192, "the screen width", "px");
        Check(ScreenHeight, 200, 8_192, "the screen height", "px");
        Check(Density, 60, 800, "the screen density", "dpi");

        if (GpuMode is { Length: > 0 } gpu && !GpuModes.Contains(gpu, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"“{gpu}” isn't a GPU mode the emulator knows.");

        // RAM below the heap can't work — the heap lives inside it.
        if (RamMb is { } ram && HeapMb is { } heap && heap >= ram)
            throw new ArgumentException($"The VM heap ({heap} MB) has to be smaller than the RAM ({ram} MB).");
    }

    static void Check(int? value, int min, int max, string what, string unit)
    {
        if (value is not { } v) return;
        if (v >= min && v <= max) return;

        var suffix = unit.Length > 0 ? " " + unit : "";
        throw new ArgumentException($"{Capitalise(what)} has to be between {min}{suffix} and {max}{suffix}.");
    }

    static string Capitalise(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    static void SetIf(IniFile config, string key, int? value)
    {
        if (value is { } v) config.Set(key, v.ToString(CultureInfo.InvariantCulture));
    }

    static int? Int(IniFile config, string key)
        => int.TryParse(config.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    static bool Yes(string? value) => string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
}
