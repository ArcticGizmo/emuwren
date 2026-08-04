using Emuwren.Core.Emulator;

namespace Emuwren.Core.Projects;

/// <summary>
/// Turns an <see cref="AvdInfo"/> read off disk into a <see cref="ProjectEmulator"/> — the "copy into
/// project" direction. The one piece of derived logic: an AVD doesn't record which packages back it, so
/// they're worked out from its system image (the image package itself, plus the platform for its API level).
/// </summary>
public static class ProjectBuilder
{
    /// <summary>
    /// Build a project entry from an AVD, under <paramref name="projectName"/>. The logical name is the AVD's
    /// name with the project's own prefix stripped if it's already there (so copying an
    /// <c>acme-web_pixel_7</c> into <c>acme-web</c> yields a logical <c>pixel_7</c>, not
    /// <c>acme-web_pixel_7</c> again). Packages are the backing system image and its
    /// <c>platforms/android-&lt;api&gt;</c>; the universally needed <c>platform-tools</c> and
    /// <c>emulator</c> are left out (see <see cref="Sdk.SdkPackage.EssentialPaths"/>).
    /// </summary>
    public static ProjectEmulator FromAvd(AvdInfo avd, string projectName)
    {
        var image = SystemImage.FromPath(avd.SystemImage);

        return new ProjectEmulator(
            Name: LogicalName(avd.Name, projectName),
            DisplayName: avd.DisplayName,
            Device: avd.DeviceProfile,
            // Normalise to the CLI's slash spelling when we can parse it; otherwise keep what's on disk.
            SystemImage: image?.Path ?? avd.SystemImage,
            Api: avd.ApiLabel,
            Abi: avd.Abi ?? image?.Abi,
            PlayStore: avd.PlayStore,
            Hardware: avd.Hardware,
            Packages: RequiredPackages(image));
    }

    /// <summary>
    /// Build an entry from scratch — a device profile plus a system image spec — <b>without</b> any AVD on
    /// disk or the image installed. This is how a project is authored for API levels you don't have yet: the
    /// recipe records what's wanted, and import (M4) downloads and creates it later.
    /// </summary>
    public static ProjectEmulator Define(
        DeviceProfile device, SystemImage image, string name, string? displayName, AvdHardware hardware) =>
        new(
            Name: name,
            DisplayName: displayName is { Length: > 0 } d ? d : name,
            Device: device.Id,
            SystemImage: image.Path,
            Api: image.ApiLabel,
            Abi: image.Abi,
            PlayStore: image.PlayStore,
            Hardware: hardware,
            Packages: RequiredPackages(image));

    /// <summary>The device-specific packages: the system image itself and the platform for its API level.</summary>
    static IReadOnlyList<string> RequiredPackages(SystemImage? image) =>
        image is null ? [] : [image.Path, "platforms/" + image.Target];

    /// <summary>The AVD name with a leading <c>&lt;project&gt;_</c> removed if present, else unchanged.</summary>
    static string LogicalName(string avdName, string projectName)
    {
        var prefix = projectName + "_";
        return avdName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? avdName[prefix.Length..]
            : avdName;
    }
}
