using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class IniFileTests
{
    /// <summary>An excerpt of a real AVD <c>config.ini</c>, comments and all.</summary>
    const string Sample = """
        AvdId=Medium_Phone
        # a comment the emulator wrote
        PlayStore.enabled=true
        abi.type=x86_64
        hw.ramSize=2048
        hw.cpu.ncore=4
        hw.device.hash2=MD5:2016577e1656e8e7c2adb0fac972beea
        image.sysdir.1=system-images/android-36/google_apis_playstore/x86_64/
        """;

    [Fact]
    public void Reads_a_value()
    {
        var ini = IniFile.Parse(Sample);

        Assert.Equal("2048", ini.Get("hw.ramSize"));
        Assert.Equal("x86_64", ini.Get("abi.type"));
    }

    [Fact]
    public void A_value_containing_an_equals_or_colon_survives()
    {
        // hw.device.hash2 is "MD5:...", and only the FIRST '=' separates key from value.
        var ini = IniFile.Parse(Sample);

        Assert.Equal("MD5:2016577e1656e8e7c2adb0fac972beea", ini.Get("hw.device.hash2"));
        Assert.Equal("system-images/android-36/google_apis_playstore/x86_64/", ini.Get("image.sysdir.1"));
    }

    [Fact]
    public void A_missing_key_reads_as_null()
        => Assert.Null(IniFile.Parse(Sample).Get("vm.heapSize"));

    [Fact]
    public void Key_lookup_is_case_insensitive()
        => Assert.Equal("2048", IniFile.Parse(Sample).Get("HW.RAMSIZE"));

    [Fact]
    public void A_comment_is_not_mistaken_for_a_key()
    {
        var keys = IniFile.Parse(Sample).Keys;

        Assert.DoesNotContain(keys, k => k.StartsWith('#'));
        Assert.Equal(7, keys.Count);
    }

    [Fact]
    public void Setting_a_key_changes_only_that_line()
    {
        var ini = IniFile.Parse(Sample);

        ini.Set("hw.ramSize", "4096");

        var text = ini.ToText();
        Assert.Contains("hw.ramSize=4096", text);
        // Everything else is intact — including the comment and the keys this app knows nothing about.
        Assert.Contains("# a comment the emulator wrote", text);
        Assert.Contains("hw.device.hash2=MD5:2016577e1656e8e7c2adb0fac972beea", text);
        Assert.Contains("image.sysdir.1=system-images/android-36/google_apis_playstore/x86_64/", text);
        Assert.Contains("AvdId=Medium_Phone", text);
    }

    [Fact]
    public void Every_untouched_line_keeps_its_position()
    {
        // A real config.ini has ~45 keys, of which Emuwren exposes eight. Reordering the rest would be a
        // gratuitous change to a file the emulator owns.
        var before = IniFile.Parse(Sample).Keys;

        var ini = IniFile.Parse(Sample);
        ini.Set("hw.cpu.ncore", "8");

        Assert.Equal(before, ini.Keys);
    }

    [Fact]
    public void Setting_a_new_key_appends_it()
    {
        var ini = IniFile.Parse(Sample);

        ini.Set("vm.heapSize", "512");

        Assert.Equal("512", ini.Get("vm.heapSize"));
        Assert.EndsWith("vm.heapSize=512" + Environment.NewLine, ini.ToText());
    }

    [Fact]
    public void Setting_a_key_keeps_the_files_own_spelling_of_it()
    {
        // The emulator is case-sensitive about some keys; a caller's casing shouldn't rewrite the file's.
        var ini = IniFile.Parse("PlayStore.enabled=true");

        ini.Set("playstore.ENABLED", "false");

        Assert.Equal("PlayStore.enabled=false" + Environment.NewLine, ini.ToText());
    }

    [Fact]
    public void Setting_null_removes_the_key()
    {
        var ini = IniFile.Parse(Sample);

        ini.Set("abi.type", null);

        Assert.Null(ini.Get("abi.type"));
        Assert.DoesNotContain("abi.type", ini.ToText());
    }

    [Fact]
    public void Removing_a_key_that_isnt_there_is_a_no_op()
    {
        var ini = IniFile.Parse(Sample);

        ini.Set("not.a.key", null);

        Assert.Equal(7, ini.Keys.Count);
    }

    [Fact]
    public void Commenting_a_key_out_keeps_its_value_but_drops_it_from_the_keys()
    {
        var ini = IniFile.Parse(Sample);

        ini.Comment("hw.ramSize");

        // No longer a live key…
        Assert.Null(ini.Get("hw.ramSize"));
        Assert.DoesNotContain("hw.ramSize", ini.Keys);
        // …but the line — value and all — is kept, commented.
        Assert.Contains("#hw.ramSize=2048", ini.ToText());
    }

    [Fact]
    public void Commenting_a_key_that_isnt_there_is_a_no_op()
    {
        var text = Sample.ReplaceLineEndings() + Environment.NewLine;
        var ini = IniFile.Parse(text);

        ini.Comment("not.a.key");

        Assert.Equal(7, ini.Keys.Count);
        Assert.Equal(text, ini.ToText()); // untouched, byte for byte
    }

    [Fact]
    public void Commented_out_settings_are_read_back_but_prose_comments_are_not()
    {
        var ini = IniFile.Parse("hw.ramSize=2048\n#hw.gpu.mode=auto\n;hw.keyboard=no\n# just a note\n");

        var commented = ini.CommentedEntries;

        Assert.Equal(2, commented.Count);
        Assert.Contains(("hw.gpu.mode", "auto"), commented);  // '#' setting
        Assert.Contains(("hw.keyboard", "no"), commented);    // ';' setting
        Assert.DoesNotContain(("hw.ramSize", "2048"), commented); // a live key, not commented
    }

    [Fact]
    public void A_key_commented_out_shows_up_in_the_commented_entries_with_its_value()
    {
        var ini = IniFile.Parse(Sample);

        ini.Comment("hw.ramSize");

        Assert.Contains(("hw.ramSize", "2048"), ini.CommentedEntries);
    }

    [Fact]
    public void SetLine_commented_turns_a_live_key_into_a_comment_in_place()
    {
        var ini = IniFile.Parse(Sample);

        ini.SetLine("hw.ramSize", "2048", commented: true);

        Assert.Null(ini.Get("hw.ramSize"));                 // no longer live
        Assert.Contains("#hw.ramSize=2048", ini.ToText());  // commented, in place
        Assert.Equal(6, ini.Keys.Count);                    // one fewer live key
    }

    [Fact]
    public void SetLine_live_uncomments_a_commented_key_without_duplicating_it()
    {
        var ini = IniFile.Parse("#hw.ramSize=2048\nhw.keyboard=yes");

        ini.SetLine("hw.ramSize", "4096", commented: false);

        var text = ini.ToText();
        Assert.Equal("4096", ini.Get("hw.ramSize"));  // now live, new value
        Assert.DoesNotContain("#hw.ramSize", text);   // the commented line is replaced, not left behind
    }

    [Fact]
    public void SetLine_appends_a_key_that_is_in_neither_form()
    {
        var ini = IniFile.Parse("hw.keyboard=yes");

        ini.SetLine("new.key", "1", commented: false);
        ini.SetLine("off.key", "2", commented: true);

        Assert.Equal("1", ini.Get("new.key"));
        Assert.Contains("#off.key=2", ini.ToText());
    }

    [Fact]
    public void A_round_trip_with_no_edits_is_byte_identical()
    {
        var text = Sample.ReplaceLineEndings() + Environment.NewLine;

        Assert.Equal(text, IniFile.Parse(text).ToText());
    }

    [Fact]
    public void Windows_and_unix_line_endings_both_parse()
    {
        Assert.Equal("1", IniFile.Parse("a=1\r\nb=2").Get("a"));
        Assert.Equal("1", IniFile.Parse("a=1\nb=2").Get("a"));
    }

    [Fact]
    public void An_empty_file_can_be_built_up()
    {
        var ini = IniFile.Empty();

        ini.Set("a", "1");
        ini.Set("b", "2");

        Assert.Equal($"a=1{Environment.NewLine}b=2{Environment.NewLine}", ini.ToText());
    }

    [Fact]
    public void Values_are_trimmed_of_incidental_spacing()
        => Assert.Equal("2048", IniFile.Parse("hw.ramSize = 2048 ").Get("hw.ramSize"));
}
