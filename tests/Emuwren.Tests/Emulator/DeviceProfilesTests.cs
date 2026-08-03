using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class DeviceProfilesTests
{
    [Fact]
    public void Every_profile_seeds_the_keys_an_avd_needs_to_boot()
    {
        foreach (var device in DeviceProfiles.All)
        {
            var seed = device.Seed();

            // The raw hardware the emulator reads at launch, independent of any registered device definition.
            Assert.True(int.Parse(seed[AvdHardware.WidthKey]) > 0);
            Assert.True(int.Parse(seed[AvdHardware.HeightKey]) > 0);
            Assert.True(int.Parse(seed[AvdHardware.DensityKey]) > 0);
            Assert.Equal(device.Id, seed["hw.device.name"]);

            // Deliberately no hash2 — it's a checksum of a registered definition we don't have.
            Assert.DoesNotContain("hw.device.hash2", seed.Keys);
        }
    }

    [Fact]
    public void The_defaults_pass_blueprint_validation()
    {
        var image = SystemImage.FromPath("system-images/android-36/google_apis/x86_64")!;

        foreach (var device in DeviceProfiles.All)
        {
            var blueprint = new AvdBlueprint("avd", null, device, image,
                RamMb: device.RamMb, HeapMb: device.HeapMb, Cores: device.Cores);

            blueprint.Validate(); // throws if a default is out of range
        }
    }

    [Fact]
    public void Overrides_win_over_the_shared_base()
    {
        // The TV profile turns the hardware keyboard off and the D-pad on, unlike a phone.
        var tv = DeviceProfiles.ById("tv_1080p")!.Seed();
        Assert.Equal("landscape", tv["hw.initialOrientation"]);
        Assert.Equal("yes", tv["hw.dPad"]);

        var phone = DeviceProfiles.ById("medium_phone")!.Seed();
        Assert.Equal("portrait", phone["hw.initialOrientation"]);
    }

    [Fact]
    public void Lookup_is_case_insensitive_and_null_safe()
    {
        Assert.NotNull(DeviceProfiles.ById("MEDIUM_PHONE"));
        Assert.Null(DeviceProfiles.ById("nope"));
        Assert.Null(DeviceProfiles.ById(null));
    }
}
