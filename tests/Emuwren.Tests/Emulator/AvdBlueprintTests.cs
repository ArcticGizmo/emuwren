using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class AvdBlueprintTests
{
    static AvdBlueprint With(string name = "avd", int? ram = null, int? heap = null, int? cores = null)
        => new(name, null, DeviceProfiles.ById("medium_phone")!,
            SystemImage.FromPath("system-images/android-36/google_apis/x86_64")!,
            RamMb: ram, HeapMb: heap, Cores: cores);

    [Theory]
    [InlineData("medium_phone_api36")]
    [InlineData("My-AVD.2")]
    public void Accepts_a_valid_name(string name) => With(name).Validate();

    [Theory]
    [InlineData("has spaces")]
    [InlineData("bang!")]
    [InlineData("slash/name")]
    [InlineData("")]
    [InlineData("   ")]
    public void Rejects_an_invalid_name(string name)
        => Assert.Throws<ArgumentException>(() => With(name).Validate());

    [Fact]
    public void Rejects_a_heap_at_or_above_the_ram()
    {
        var ex = Assert.Throws<ArgumentException>(() => With(ram: 2048, heap: 2048).Validate());
        Assert.Contains("heap", ex.Message);
    }

    [Fact]
    public void Rejects_out_of_range_resources()
        => Assert.Throws<ArgumentException>(() => With(ram: 64).Validate());

    [Fact]
    public void The_display_name_falls_back_to_the_name()
    {
        Assert.Equal("avd", With("avd").EffectiveDisplayName);

        var named = new AvdBlueprint("avd", "My Phone", DeviceProfiles.ById("medium_phone")!,
            SystemImage.FromPath("system-images/android-36/google_apis/x86_64")!);
        Assert.Equal("My Phone", named.EffectiveDisplayName);
    }
}
