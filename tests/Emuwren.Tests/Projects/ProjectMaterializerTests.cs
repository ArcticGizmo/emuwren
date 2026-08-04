using Emuwren.Core.Emulator;
using Emuwren.Core.Projects;
using Emuwren.Tests.Emulator;

namespace Emuwren.Tests.Projects;

/// <summary>
/// Materialising a project emulator into a real AVD, against a <see cref="TempAvdHome"/> — real files,
/// because that's exactly what the primitive writes.
/// </summary>
public class ProjectMaterializerTests
{
    static ProjectEmulator Entry(
        string name = "pixel_7_api34",
        string systemImage = "system-images/android-34/google_apis_playstore/x86_64",
        string device = "medium_phone")
        => new(name, "Pixel 7", device, systemImage, "34", "x86_64",
            PlayStore: true, Hardware: new AvdHardware(3072, 512, 6, 1080, 2400, 420, "host", ColdBoot: true),
            Packages: [systemImage, "platforms/android-34"]);

    [Fact]
    public void Creates_a_prefixed_avd_from_the_recipe()
    {
        using var home = new TempAvdHome();
        var project = Project.Empty("acme-web").WithEmulator(Entry());

        var created = new ProjectMaterializer(home.Store).Create(project, project.Emulators[0]);

        Assert.Equal("acme-web_pixel_7_api34", created.Name);
        // The recipe's hardware came through.
        Assert.Equal(3072, created.Hardware.RamMb);
        Assert.Equal(6, created.Hardware.Cores);
        Assert.Equal("host", created.Hardware.GpuMode);
        Assert.True(created.Hardware.ColdBoot);
        // The system image and device identity survived.
        Assert.Equal("system-images/android-34/google_apis_playstore/x86_64/", created.SystemImage);
        Assert.Equal("medium_phone", created.DeviceProfile);
        Assert.True(created.PlayStore);
        // And it's really on disk, readable by the normal store.
        Assert.NotNull(home.Store.Load("acme-web_pixel_7_api34"));
    }

    [Fact]
    public void Leaves_any_source_device_of_the_same_base_name_untouched()
    {
        using var home = new TempAvdHome();
        // A pre-existing device with the un-prefixed name — the "your own copy" that must survive.
        home.Add("pixel_7_api34");
        var project = Project.Empty("acme-web").WithEmulator(Entry());

        new ProjectMaterializer(home.Store).Create(project, project.Emulators[0]);

        Assert.NotNull(home.Store.Load("pixel_7_api34"));          // original intact
        Assert.NotNull(home.Store.Load("acme-web_pixel_7_api34")); // project copy added
        Assert.Equal(2, home.Store.List().Count);
    }

    [Fact]
    public void Refuses_when_the_prefixed_avd_already_exists()
    {
        using var home = new TempAvdHome();
        home.Add("acme-web_pixel_7_api34");
        var project = Project.Empty("acme-web").WithEmulator(Entry());

        var ex = Assert.Throws<InvalidOperationException>(
            () => new ProjectMaterializer(home.Store).Create(project, project.Emulators[0]));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public void Falls_back_to_a_generic_profile_but_keeps_an_unknown_device_name()
    {
        using var home = new TempAvdHome();
        // A device id that isn't one of the curated profiles (e.g. from Android Studio).
        var project = Project.Empty("acme-web").WithEmulator(Entry(device: "pixel_7"));

        var created = new ProjectMaterializer(home.Store).Create(project, project.Emulators[0]);

        Assert.Equal("pixel_7", created.DeviceProfile); // the recorded device name survived
    }

    [Fact]
    public void Refuses_a_recipe_whose_system_image_cannot_be_parsed()
    {
        using var home = new TempAvdHome();
        var project = Project.Empty("acme-web").WithEmulator(Entry(systemImage: "nonsense"));

        Assert.Throws<InvalidOperationException>(
            () => new ProjectMaterializer(home.Store).Create(project, project.Emulators[0]));
    }
}
