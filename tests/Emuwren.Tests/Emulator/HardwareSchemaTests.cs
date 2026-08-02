using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

/// <summary>
/// Parsing and validating against the emulator's <c>hardware-properties.ini</c>. Backed by a captured real
/// copy (<c>Fixtures/hardware-properties.ini</c>, emulator 36.6.11) so the parser is held to the real format,
/// not a hand-made one.
/// </summary>
public class HardwareSchemaTests
{
    static HardwareSchema Real()
        => HardwareSchema.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "hardware-properties.ini")));

    [Fact]
    public void Parses_every_property_in_the_file()
        => Assert.Equal(156, Real().Count);

    [Fact]
    public void Reads_a_typed_key_with_its_default_and_description()
    {
        var ram = Real().Get("hw.ramSize");

        Assert.NotNull(ram);
        Assert.Equal(HardwarePropertyType.Integer, ram!.Type);
        Assert.False(string.IsNullOrWhiteSpace(ram.Description));
    }

    [Fact]
    public void Reads_a_string_key_with_an_enum()
    {
        var gpu = Real().Get("hw.gpu.mode");

        Assert.NotNull(gpu);
        Assert.Equal(HardwarePropertyType.String, gpu!.Type);
        Assert.Contains("auto", gpu.Enum);
        Assert.Contains("host", gpu.Enum);
    }

    [Fact]
    public void Lookup_is_case_insensitive_and_unknown_keys_are_null()
    {
        var schema = Real();
        Assert.NotNull(schema.Get("HW.RAMSIZE"));
        Assert.Null(schema.Get("not.a.real.key"));
        Assert.Null(schema.Get(""));
    }

    [Fact]
    public void An_absent_file_parses_to_an_empty_schema()
        => Assert.Equal(0, HardwareSchema.Empty.Count);

    // --- Validation ---

    static HardwareProperty Prop(HardwarePropertyType type, params string[] @enum)
        => new("k", type, null, @enum, null);

    [Theory]
    [InlineData("2048", true)]
    [InlineData("-1", true)]
    [InlineData("2048.5", false)]
    [InlineData("lots", false)]
    [InlineData("", false)]
    public void Integer_values_are_validated(string value, bool ok)
        => Assert.Equal(ok, Prop(HardwarePropertyType.Integer).Validate(value).Status == HardwareValueStatus.Ok);

    [Theory]
    [InlineData("yes", true)]
    [InlineData("no", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", true)]
    [InlineData("maybe", false)]
    public void Boolean_values_accept_yes_no_true_false(string value, bool ok)
        => Assert.Equal(ok, Prop(HardwarePropertyType.Boolean).Validate(value).Status == HardwareValueStatus.Ok);

    [Theory]
    [InlineData("512M", true)]
    [InlineData("6G", true)]
    [InlineData("6442450944", true)]
    [InlineData("6 gigs", false)]
    [InlineData("M", false)]
    public void Disk_sizes_accept_a_byte_count_with_an_optional_suffix(string value, bool ok)
        => Assert.Equal(ok, Prop(HardwarePropertyType.DiskSize).Validate(value).Status == HardwareValueStatus.Ok);

    [Fact]
    public void A_plain_string_accepts_anything()
        => Assert.Equal(HardwareValueStatus.Ok, Prop(HardwarePropertyType.String).Validate("whatever").Status);

    [Fact]
    public void An_off_enum_value_is_a_warning_not_an_error()
    {
        // Enum lists in the file are sometimes narrower than what the emulator accepts, so a miss is a nudge.
        var result = Prop(HardwarePropertyType.String, "auto", "host", "software").Validate("swiftshader_indirect");

        Assert.Equal(HardwareValueStatus.Warning, result.Status);
    }

    [Fact]
    public void A_listed_enum_value_is_ok()
        => Assert.Equal(HardwareValueStatus.Ok,
            Prop(HardwarePropertyType.String, "auto", "host").Validate("host").Status);
}
