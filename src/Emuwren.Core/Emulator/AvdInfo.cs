namespace Emuwren.Core.Emulator;

/// <summary>
/// One virtual device, as read off disk. The state of the machine, not of the emulator process — see
/// <see cref="RunningAvd"/> for that.
/// </summary>
/// <param name="Name">The AVD's id, and what every command takes: <c>medium_phone</c>.</param>
/// <param name="DisplayName"><c>avd.ini.displayname</c>, e.g. "Medium Phone". Falls back to the name.</param>
/// <param name="Target">The <c>&lt;name&gt;.ini</c> target, e.g. <c>android-36</c>.</param>
/// <param name="Abi"><c>abi.type</c>, e.g. <c>x86_64</c>.</param>
/// <param name="SystemImage"><c>image.sysdir.1</c>, the system image the AVD boots.</param>
/// <param name="DeviceProfile"><c>hw.device.name</c>, the profile it was created from.</param>
/// <param name="PlayStore"><c>PlayStore.enabled</c> — a Play-enabled image behaves differently (no root).</param>
/// <param name="Hardware">The settings Emuwren can change.</param>
/// <param name="Directory">The <c>&lt;name&gt;.avd</c> folder.</param>
public sealed record AvdInfo(
    string Name,
    string DisplayName,
    string? Target,
    string? Abi,
    string? SystemImage,
    string? DeviceProfile,
    bool PlayStore,
    AvdHardware Hardware,
    string Directory)
{
    /// <summary>
    /// The API level, dug out of the target (<c>android-36</c>) or the system image path. Kept as the
    /// label rather than a number because a target can be a codename (<c>android-CANARY</c>).
    /// </summary>
    public string? ApiLabel
    {
        get
        {
            const string prefix = "android-";
            if (Target is { Length: > 0 } target && target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return target[prefix.Length..];

            // Fall back to the system image path: "system-images/android-36/google_apis_playstore/x86_64/".
            if (SystemImage is { Length: > 0 } image)
            {
                var parts = image.Split('/', StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                    if (part.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return part[prefix.Length..];
            }

            return null;
        }
    }

    /// <summary>The system image's flavour (<c>google_apis_playstore</c>), or null.</summary>
    public string? ImageVariant
    {
        get
        {
            if (SystemImage is not { Length: > 0 }) return null;
            var parts = SystemImage.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // .../android-36/<variant>/<abi>/ — the variant is second from the end.
            return parts.Length >= 2 ? parts[^2] : null;
        }
    }

    /// <summary>A one-line summary for the list: "API 36 · x86_64 · google_apis_playstore".</summary>
    public string Summary => string.Join(" · ",
        new[]
        {
            ApiLabel is { Length: > 0 } api ? "API " + api : null,
            Abi,
            ImageVariant,
        }.Where(s => s is { Length: > 0 }));
}

/// <summary>
/// A running emulator, as adb sees it.
/// </summary>
/// <param name="Serial">The adb serial, e.g. <c>emulator-5554</c>. Every adb command needs this.</param>
/// <param name="State"><c>device</c> when it's ready, <c>offline</c> while it's still coming up.</param>
/// <param name="AvdName">Which AVD it is, resolved via <c>adb -s … emu avd name</c>. Null if unknown.</param>
/// <param name="Model">The <c>model:</c> field from <c>adb devices -l</c>, when present.</param>
public sealed record RunningAvd(string Serial, string State, string? AvdName, string? Model)
{
    /// <summary>Booted and accepting commands.</summary>
    public bool Ready => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);

    /// <summary>An emulator rather than a physical handset (which adb also lists).</summary>
    public bool IsEmulator => Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase);
}
