using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class AvdHardwareTests
{
    /// <summary>The hardware keys as a real <c>config.ini</c> writes them.</summary>
    const string Real = """
        hw.ramSize=2048
        vm.heapSize=228
        hw.cpu.ncore=4
        hw.lcd.width=1080
        hw.lcd.height=2400
        hw.lcd.density=420
        hw.gpu.mode=auto
        fastboot.forceColdBoot=no
        hw.camera.back=virtualscene
        """;

    [Fact]
    public void Reads_the_real_keys()
    {
        var hardware = AvdHardware.From(IniFile.Parse(Real));

        Assert.Equal(2048, hardware.RamMb);
        Assert.Equal(228, hardware.HeapMb);
        Assert.Equal(4, hardware.Cores);
        Assert.Equal(1080, hardware.ScreenWidth);
        Assert.Equal(2400, hardware.ScreenHeight);
        Assert.Equal(420, hardware.Density);
        Assert.Equal("auto", hardware.GpuMode);
        Assert.False(hardware.ColdBoot);
    }

    [Fact]
    public void An_absent_key_reads_as_null_rather_than_zero()
    {
        // Zero would be indistinguishable from "the user asked for 0 MB of RAM".
        var hardware = AvdHardware.From(IniFile.Parse("hw.ramSize=2048"));

        Assert.Equal(2048, hardware.RamMb);
        Assert.Null(hardware.HeapMb);
        Assert.Null(hardware.GpuMode);
    }

    [Fact]
    public void ColdBoot_reads_the_yes_no_spelling()
    {
        Assert.True(AvdHardware.From(IniFile.Parse("fastboot.forceColdBoot=yes")).ColdBoot);
        Assert.False(AvdHardware.From(IniFile.Parse("fastboot.forceColdBoot=no")).ColdBoot);
        Assert.False(AvdHardware.From(IniFile.Empty()).ColdBoot);
    }

    [Fact]
    public void Applying_writes_only_its_own_keys()
    {
        var config = IniFile.Parse(Real);

        (AvdHardware.From(config) with { RamMb = 4096, Cores = 8 }).ApplyTo(config);

        Assert.Equal("4096", config.Get("hw.ramSize"));
        Assert.Equal("8", config.Get("hw.cpu.ncore"));
        // A key Emuwren has no opinion about survives untouched.
        Assert.Equal("virtualscene", config.Get("hw.camera.back"));
    }

    [Fact]
    public void A_null_value_leaves_the_key_alone_rather_than_deleting_it()
    {
        // "I'm not changing this" and "remove this" are different intentions, and deleting a key the
        // emulator expects would change how the AVD boots.
        var config = IniFile.Parse(Real);

        new AvdHardware(null, null, null, null, null, null, null, ColdBoot: false).ApplyTo(config);

        Assert.Equal("2048", config.Get("hw.ramSize"));
        Assert.Equal("228", config.Get("vm.heapSize"));
        Assert.Equal("auto", config.Get("hw.gpu.mode"));
    }

    [Fact]
    public void ColdBoot_is_always_written_because_a_bool_has_no_unset_state()
    {
        var config = IniFile.Parse(Real);

        (AvdHardware.From(config) with { ColdBoot = true }).ApplyTo(config);

        Assert.Equal("yes", config.Get("fastboot.forceColdBoot"));
    }

    [Fact]
    public void A_round_trip_through_read_and_write_changes_nothing()
    {
        var config = IniFile.Parse(Real);
        var before = config.ToText();

        AvdHardware.From(config).ApplyTo(config);

        Assert.Equal(before, config.ToText());
    }

    // --- Validation ---

    [Fact]
    public void Sensible_values_validate()
        => AvdHardware.From(IniFile.Parse(Real)).Validate();

    [Theory]
    [InlineData(64)]        // a slipped digit
    [InlineData(200_000)]
    public void Absurd_ram_is_rejected(int ram)
    {
        var hardware = AvdHardware.From(IniFile.Parse(Real)) with { RamMb = ram };

        var ex = Assert.Throws<ArgumentException>(hardware.Validate);
        Assert.Contains("RAM", ex.Message);
    }

    [Fact]
    public void A_heap_at_or_above_the_ram_is_rejected()
    {
        // The heap lives inside the RAM, so this can't work — and the emulator's own failure gives no clue.
        var hardware = AvdHardware.From(IniFile.Parse(Real)) with { RamMb = 2048, HeapMb = 2048 };

        var ex = Assert.Throws<ArgumentException>(hardware.Validate);
        Assert.Contains("smaller than the RAM", ex.Message);
    }

    [Fact]
    public void An_unknown_gpu_mode_is_rejected()
    {
        var hardware = AvdHardware.From(IniFile.Parse(Real)) with { GpuMode = "turbo" };

        var ex = Assert.Throws<ArgumentException>(hardware.Validate);
        Assert.Contains("turbo", ex.Message);
    }

    [Fact]
    public void Every_offered_gpu_mode_validates()
    {
        foreach (var mode in AvdHardware.GpuModes)
            (AvdHardware.From(IniFile.Parse(Real)) with { GpuMode = mode }).Validate();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(128)]
    public void An_absurd_core_count_is_rejected(int cores)
    {
        var hardware = AvdHardware.From(IniFile.Parse(Real)) with { Cores = cores };

        Assert.Throws<ArgumentException>(hardware.Validate);
    }

    [Fact]
    public void Unset_values_are_not_validated_against_a_range()
    {
        // Nothing to check when the user isn't changing the field.
        new AvdHardware(null, null, null, null, null, null, null, false).Validate();
    }
}
