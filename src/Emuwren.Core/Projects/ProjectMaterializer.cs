using Emuwren.Core.Emulator;

namespace Emuwren.Core.Projects;

/// <summary>
/// Turns a <see cref="ProjectEmulator"/> recipe into a real AVD on disk, named
/// <c>&lt;project&gt;_&lt;name&gt;</c>. The one primitive shared by "copy into project" (M3) and import
/// (M4): both create a fresh, prefixed device from the recipe — never a move, never a rename. It reuses the
/// tested <see cref="AvdStore.Create"/> path, so the device is a normal Emuwren-made AVD.
/// </summary>
/// <remarks>
/// Spec-based, not a disk clone: the new AVD carries the recipe's device, image and hardware and starts
/// clean — no snapshots or user data. That's what a teammate's import produces too (they only have the
/// recipe), so copying locally and importing remotely land in the same place.
/// </remarks>
public sealed class ProjectMaterializer(AvdStore store)
{
    /// <summary>
    /// Create the AVD for <paramref name="emulator"/> under <paramref name="project"/>. Returns the device
    /// read back off disk.
    /// </summary>
    /// <exception cref="InvalidOperationException">An AVD of the physical name already exists, or the
    /// recipe's system image path isn't a recognised package (so the device can't be recreated).</exception>
    /// <exception cref="ArgumentException">The recipe's hardware is out of range.</exception>
    public AvdInfo Create(Project project, ProjectEmulator emulator)
    {
        var physicalName = project.PhysicalName(emulator);

        emulator.Hardware.Validate();

        var image = SystemImage.FromPath(emulator.SystemImage)
            ?? throw new InvalidOperationException(
                $"Can't recreate “{physicalName}”: its system image " +
                $"“{emulator.SystemImage}” isn't a recognised package path.");

        // The device profile seeds sensors, cameras and the like. When the recipe's device isn't one of the
        // curated profiles (it came from Android Studio, say), fall back to a generic phone but keep the
        // recorded hw.device.name via the overrides below, so the device identity survives.
        var device = DeviceProfiles.ById(emulator.Device)
            ?? DeviceProfiles.ById("medium_phone")
            ?? DeviceProfiles.All[0];

        // Everything the recipe pins goes in as overrides, layered last so it wins over the device seed:
        // the exact hardware (RAM, heap, cores, screen, density, GPU, cold-boot) and the device name.
        var extra = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in emulator.Hardware.ToConfigKeys()) extra[key] = value;
        if (emulator.Device is { Length: > 0 } deviceName) extra["hw.device.name"] = deviceName;

        var blueprint = new AvdBlueprint(
            Name: physicalName,
            DisplayName: emulator.DisplayName,
            Device: device,
            Image: image,
            Extra: extra);

        return store.Create(blueprint);
    }
}
