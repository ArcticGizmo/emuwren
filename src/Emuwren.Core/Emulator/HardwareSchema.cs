using System.Globalization;

namespace Emuwren.Core.Emulator;

/// <summary>The value type a hardware property takes, from its <c>type =</c> field.</summary>
public enum HardwarePropertyType { String, Boolean, Integer, DiskSize }

/// <summary>How a value measured up to its property's schema.</summary>
public enum HardwareValueStatus
{
    /// <summary>Valid, or nothing to check.</summary>
    Ok,

    /// <summary>Suspect but not necessarily wrong — e.g. off the (sometimes-incomplete) enum list.</summary>
    Warning,

    /// <summary>Wrong for the property's type — a whole number field with letters in it.</summary>
    Error,
}

/// <summary>The outcome of validating one value against its property.</summary>
public sealed record HardwareValidation(HardwareValueStatus Status, string? Message)
{
    public static readonly HardwareValidation Ok = new(HardwareValueStatus.Ok, null);
}

/// <summary>
/// One property from the emulator's <c>hardware-properties.ini</c>: its name, type, default, any enum of
/// allowed values, and a human description. This is the emulator's own schema for an AVD's <c>config.ini</c>,
/// so it's the authority on what a key means and what a valid value looks like.
/// </summary>
public sealed record HardwareProperty(
    string Name,
    HardwarePropertyType Type,
    string? Default,
    IReadOnlyList<string> Enum,
    string? Description)
{
    /// <summary>
    /// Check <paramref name="value"/> against this property. Type mismatches are errors; a value that's off
    /// an enum list is only a warning, because those lists in the file are sometimes narrower than what the
    /// emulator actually accepts (e.g. <c>hw.gpu.mode</c>).
    /// </summary>
    public HardwareValidation Validate(string? value)
    {
        var v = (value ?? "").Trim();

        if (Enum.Count > 0)
            return Enum.Any(e => string.Equals(e, v, StringComparison.OrdinalIgnoreCase))
                ? HardwareValidation.Ok
                : new(HardwareValueStatus.Warning, $"Not a listed value — usually one of: {string.Join(", ", Enum)}.");

        return Type switch
        {
            HardwarePropertyType.Boolean => IsBoolean(v)
                ? HardwareValidation.Ok
                : new(HardwareValueStatus.Error, "Expected yes or no."),
            HardwarePropertyType.Integer => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                ? HardwareValidation.Ok
                : new(HardwareValueStatus.Error, "Expected a whole number."),
            HardwarePropertyType.DiskSize => IsDiskSize(v)
                ? HardwareValidation.Ok
                : new(HardwareValueStatus.Error, "Expected a size like 512M, 6G, or a byte count."),
            _ => HardwareValidation.Ok, // a plain string — anything goes
        };
    }

    static bool IsBoolean(string v) =>
        v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("no", StringComparison.OrdinalIgnoreCase)
        || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>A byte count, optionally suffixed K/M/G/B — the emulator's disk-size grammar.</summary>
    static bool IsDiskSize(string v)
    {
        if (v.Length == 0) return false;
        var digits = v[^1] is 'k' or 'K' or 'm' or 'M' or 'g' or 'G' or 'b' or 'B' ? v[..^1] : v;
        return digits.Length > 0 && digits.All(char.IsAsciiDigit);
    }
}

/// <summary>
/// The parsed <c>hardware-properties.ini</c> — a lookup from key to its <see cref="HardwareProperty"/>. The
/// file ships inside the installed <c>emulator</c> package and is tied to that package's version, not to any
/// Android API level, so it's the current, authoritative schema for whatever emulator is installed.
/// </summary>
public sealed class HardwareSchema
{
    readonly IReadOnlyDictionary<string, HardwareProperty> _byName;

    /// <summary>A schema that knows nothing — used when the emulator (and so the file) isn't installed.</summary>
    public static readonly HardwareSchema Empty =
        new(new Dictionary<string, HardwareProperty>(StringComparer.OrdinalIgnoreCase));

    HardwareSchema(IReadOnlyDictionary<string, HardwareProperty> byName) => _byName = byName;

    /// <summary>How many properties the schema defines.</summary>
    public int Count => _byName.Count;

    /// <summary>Every property, unordered.</summary>
    public IReadOnlyCollection<HardwareProperty> All => (IReadOnlyCollection<HardwareProperty>)_byName.Values;

    /// <summary>The property for <paramref name="key"/> (case-insensitive), or null if it isn't a known key.</summary>
    public HardwareProperty? Get(string? key)
        => key is { Length: > 0 } && _byName.TryGetValue(key, out var property) ? property : null;

    /// <summary>
    /// Parse the file's text. Each property is a run of <c>field = value</c> lines beginning with
    /// <c>name</c>; <c>#</c> lines and blanks separate and annotate them and are ignored.
    /// </summary>
    public static HardwareSchema Parse(string text)
    {
        var byName = new Dictionary<string, HardwareProperty>(StringComparer.OrdinalIgnoreCase);

        string? name = null, type = null, def = null, enumRaw = null, description = null, summary = null;

        void Flush()
        {
            if (name is { Length: > 0 })
                byName[name] = new HardwareProperty(name, MapType(type), def, ParseEnum(enumRaw),
                    description is { Length: > 0 } ? description : summary);
            name = type = def = enumRaw = description = summary = null;
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimStart();
            if (line.Length == 0 || line[0] == '#') continue;

            var equals = line.IndexOf('=');
            if (equals <= 0) continue;

            var field = line[..equals].Trim().ToLowerInvariant();
            var value = line[(equals + 1)..].Trim();

            switch (field)
            {
                case "name": Flush(); name = value; break;   // a new name ends the previous property
                case "type": type = value; break;
                case "default": def = value; break;
                case "enum": enumRaw = value; break;
                case "abstract": summary = value; break;
                case "description": description = value; break;
            }
        }
        Flush();

        return new HardwareSchema(byName);
    }

    static HardwarePropertyType MapType(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "boolean" => HardwarePropertyType.Boolean,
        "integer" => HardwarePropertyType.Integer,
        "disksize" => HardwarePropertyType.DiskSize,
        _ => HardwarePropertyType.String,
    };

    static IReadOnlyList<string> ParseEnum(string? raw)
        => raw is { Length: > 0 }
            ? raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
}
