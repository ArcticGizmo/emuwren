using System.Text.RegularExpressions;

namespace Emuwren.Core.Emulator;

/// <summary>
/// Everything needed to synthesise a new AVD: a form factor, a system image, a name, and any resource or
/// raw-config tweaks on top. <see cref="AvdStore.Create"/> turns one of these into the two files on disk.
/// </summary>
/// <param name="Name">The AVD id — what every command takes, and the <c>&lt;name&gt;.ini</c> / <c>.avd</c>
/// stem. Constrained to the characters the tools accept.</param>
/// <param name="DisplayName"><c>avd.ini.displayname</c>. Blank falls back to the name.</param>
/// <param name="Device">The form factor and its hardware seed.</param>
/// <param name="Image">The system image to boot.</param>
/// <param name="RamMb">Override <c>hw.ramSize</c>; null keeps the device default.</param>
/// <param name="HeapMb">Override <c>vm.heapSize</c>; null keeps the device default.</param>
/// <param name="Cores">Override <c>hw.cpu.ncore</c>; null keeps the device default.</param>
/// <param name="Extra">Arbitrary extra config.ini keys, layered last — the "any setting" escape hatch.</param>
public sealed partial record AvdBlueprint(
    string Name,
    string? DisplayName,
    DeviceProfile Device,
    SystemImage Image,
    int? RamMb = null,
    int? HeapMb = null,
    int? Cores = null,
    IReadOnlyDictionary<string, string>? Extra = null)
{
    /// <summary>The characters the AVD tools accept in a name — letters, digits, dot, underscore, hyphen.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex NamePattern();

    /// <summary>What <c>avd.ini.displayname</c> becomes: the display name, or the name when it's blank.</summary>
    public string EffectiveDisplayName => DisplayName is { Length: > 0 } d ? d : Name;

    /// <summary>
    /// Throws a user-facing <see cref="ArgumentException"/> if the request can't produce a valid AVD. The
    /// resource bounds are reused from <see cref="AvdHardware"/> so the create form and the configure tab
    /// agree on what's sane.
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
            throw new ArgumentException("Give the virtual device a name.");

        if (!NamePattern().IsMatch(Name))
            throw new ArgumentException(
                $"“{Name}” can't be a device name — use only letters, digits, dots, underscores and hyphens.");

        // Reuse the hardware bounds (and the heap-below-RAM rule) rather than restating them.
        new AvdHardware(RamMb, HeapMb, Cores, null, null, null, null, ColdBoot: false).Validate();
    }
}
