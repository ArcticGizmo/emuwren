using Emuwren.Core.Emulator;
using Emuwren.Core.Projects;

namespace Emuwren.Tests.Projects;

public class ProjectBuilderTests
{
    static AvdInfo Avd(
        string name = "pixel_7_api34",
        string? systemImage = "system-images/android-34/google_apis_playstore/x86_64/",
        string? abi = "x86_64",
        bool playStore = true)
        => new(
            Name: name,
            DisplayName: "Pixel 7",
            Target: "android-34",
            Abi: abi,
            SystemImage: systemImage,
            DeviceProfile: "pixel_7",
            PlayStore: playStore,
            Hardware: new AvdHardware(2048, 228, 4, 1080, 2400, 420, "auto", ColdBoot: false),
            Directory: @"C:\avd\pixel_7_api34.avd");

    [Fact]
    public void Carries_the_identity_and_hardware_over()
    {
        var e = ProjectBuilder.FromAvd(Avd(), "acme-web");

        Assert.Equal("pixel_7_api34", e.Name);
        Assert.Equal("Pixel 7", e.DisplayName);
        Assert.Equal("pixel_7", e.Device);
        Assert.Equal("34", e.Api);
        Assert.Equal("x86_64", e.Abi);
        Assert.True(e.PlayStore);
        Assert.Equal(2048, e.Hardware.RamMb);
        Assert.Equal("auto", e.Hardware.GpuMode);
    }

    [Fact]
    public void Required_packages_are_the_system_image_and_its_platform()
    {
        var e = ProjectBuilder.FromAvd(Avd(), "acme-web");

        Assert.Equal(
            new[] { "system-images/android-34/google_apis_playstore/x86_64", "platforms/android-34" },
            e.Packages);
    }

    [Fact]
    public void Normalises_the_system_image_path_dropping_the_trailing_slash()
    {
        var e = ProjectBuilder.FromAvd(Avd(), "acme-web");

        Assert.Equal("system-images/android-34/google_apis_playstore/x86_64", e.SystemImage);
    }

    [Fact]
    public void Strips_the_project_prefix_from_the_logical_name_when_already_present()
    {
        // Copying a device that already belongs to the project (or was named as if it did) keeps the
        // logical name clean rather than doubling the prefix.
        var e = ProjectBuilder.FromAvd(Avd(name: "acme-web_pixel_7_api34"), "acme-web");

        Assert.Equal("pixel_7_api34", e.Name);
    }

    [Fact]
    public void An_unparseable_system_image_leaves_the_packages_empty_but_keeps_the_raw_path()
    {
        var e = ProjectBuilder.FromAvd(Avd(systemImage: "something-odd"), "acme-web");

        Assert.Empty(e.Packages);
        Assert.Equal("something-odd", e.SystemImage);
    }

    [Fact]
    public void Define_builds_a_recipe_from_a_device_and_an_image_spec()
    {
        var device = DeviceProfiles.ById("medium_phone")!;
        var image = SystemImage.FromPath("system-images/android-35/google_apis/arm64-v8a")!;
        var hardware = new AvdHardware(4096, 512, 8, 1080, 2400, 420, "host", ColdBoot: false);

        var e = ProjectBuilder.Define(device, image, "pixel_api35", "Pixel · API 35", hardware);

        Assert.Equal("pixel_api35", e.Name);
        Assert.Equal("Pixel · API 35", e.DisplayName);
        Assert.Equal("medium_phone", e.Device);
        Assert.Equal("system-images/android-35/google_apis/arm64-v8a", e.SystemImage);
        Assert.Equal("35", e.Api);
        Assert.Equal("arm64-v8a", e.Abi);
        Assert.Equal(4096, e.Hardware.RamMb);
        Assert.Equal(
            new[] { "system-images/android-35/google_apis/arm64-v8a", "platforms/android-35" },
            e.Packages);
    }

    [Fact]
    public void Define_falls_back_to_the_name_when_no_display_name_is_given()
    {
        var device = DeviceProfiles.ById("medium_phone")!;
        var image = SystemImage.FromPath("system-images/android-35/default/x86_64")!;

        var e = ProjectBuilder.Define(device, image, "pixel_api35", "",
            new AvdHardware(2048, 256, 4, 1080, 2400, 420, "auto", false));

        Assert.Equal("pixel_api35", e.DisplayName);
    }
}
