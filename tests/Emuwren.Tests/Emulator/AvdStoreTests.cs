using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class AvdStoreTests
{
    [Fact]
    public void Lists_nothing_when_the_avd_home_doesnt_exist()
    {
        var store = new AvdStore(Path.Combine(Path.GetTempPath(), "emuwren-no-such-" + Guid.NewGuid()));

        Assert.Empty(store.List());
    }

    [Fact]
    public void Reads_a_real_avd_off_disk()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");

        var avd = Assert.Single(home.Store.List());

        Assert.Equal("medium_phone", avd.Name);
        Assert.Equal("Medium Phone", avd.DisplayName);
        Assert.Equal("android-36", avd.Target);
        Assert.Equal("x86_64", avd.Abi);
        Assert.Equal("medium_phone", avd.DeviceProfile);
        Assert.True(avd.PlayStore);
        Assert.Equal(2048, avd.Hardware.RamMb);
        Assert.Equal(228, avd.Hardware.HeapMb);
    }

    [Fact]
    public void Derives_the_api_level_from_the_target()
    {
        using var home = new TempAvdHome();
        home.Add("phone", target: "android-36");

        Assert.Equal("36", home.Store.Load("phone")!.ApiLabel);
    }

    [Fact]
    public void Falls_back_to_the_system_image_path_for_the_api_level()
    {
        using var home = new TempAvdHome();
        // A pointer with no target at all — write one by hand.
        var directory = home.Add("phone");
        File.WriteAllText(Path.Combine(home.Root, "phone.ini"), $"path={directory}{Environment.NewLine}");

        Assert.Equal("36", home.Store.Load("phone")!.ApiLabel);
    }

    [Fact]
    public void A_codename_target_keeps_its_label()
    {
        using var home = new TempAvdHome();
        home.Add("canary", target: "android-CANARY");

        Assert.Equal("CANARY", home.Store.Load("canary")!.ApiLabel);
    }

    [Fact]
    public void Derives_the_image_variant_from_the_system_image_path()
    {
        using var home = new TempAvdHome();
        home.Add("phone");

        Assert.Equal("google_apis_playstore", home.Store.Load("phone")!.ImageVariant);
    }

    [Fact]
    public void Summarises_the_device_for_the_list()
    {
        using var home = new TempAvdHome();
        home.Add("phone");

        Assert.Equal("API 36 · x86_64 · google_apis_playstore", home.Store.Load("phone")!.Summary);
    }

    [Fact]
    public void The_pointers_path_wins_so_an_avd_can_live_elsewhere()
    {
        using var home = new TempAvdHome();
        var elsewhere = Path.Combine(home.Root, "somewhere-else");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "config.ini"), "hw.ramSize=8192");
        File.WriteAllText(Path.Combine(home.Root, "moved.ini"),
            $"path={elsewhere}{Environment.NewLine}target=android-35{Environment.NewLine}");

        var avd = home.Store.Load("moved");

        Assert.Equal(elsewhere, avd!.Directory);
        Assert.Equal(8192, avd.Hardware.RamMb);
    }

    [Fact]
    public void Lists_several_avds_in_name_order()
    {
        using var home = new TempAvdHome();
        home.Add("zebra");
        home.Add("aardvark");

        Assert.Equal(["aardvark", "zebra"], home.Store.List().Select(a => a.Name).ToArray());
    }

    [Fact]
    public void An_avd_with_no_config_still_lists_rather_than_breaking_the_whole_list()
    {
        using var home = new TempAvdHome();
        home.Add("good");
        // A pointer with nothing behind it — a half-deleted AVD.
        File.WriteAllText(Path.Combine(home.Root, "broken.ini"),
            $"path={Path.Combine(home.Root, "broken.avd")}{Environment.NewLine}");

        var names = home.Store.List().Select(a => a.Name).ToArray();

        Assert.Equal(["broken", "good"], names);
    }

    [Fact]
    public void Loading_an_unknown_avd_returns_null()
    {
        using var home = new TempAvdHome();

        Assert.Null(home.Store.Load("nope"));
    }

    // --- Saving ---

    [Fact]
    public void Saving_hardware_changes_only_the_keys_it_owns()
    {
        using var home = new TempAvdHome();
        home.Add("phone");
        var before = File.ReadAllText(home.ConfigPath("phone"));

        home.Store.SaveHardware("phone", new AvdHardware(4096, 512, 8, 1440, 3120, 560, "host", true));

        var after = File.ReadAllText(home.ConfigPath("phone"));
        Assert.Contains("hw.ramSize=4096", after);
        Assert.Contains("vm.heapSize=512", after);
        Assert.Contains("hw.cpu.ncore=8", after);
        Assert.Contains("hw.gpu.mode=host", after);
        Assert.Contains("fastboot.forceColdBoot=yes", after);

        // The ~15 keys Emuwren has no opinion about are all still there, unchanged.
        foreach (var key in new[]
                 {
                     "AvdId=Medium_Phone", "PlayStore.enabled=true", "abi.type=x86_64",
                     "disk.dataPartition.size=6G", "hw.camera.back=virtualscene",
                     "hw.device.hash2=MD5:2016577e1656e8e7c2adb0fac972beea", "sdcard.size=512M",
                     "image.sysdir.1=system-images/android-36/google_apis_playstore/x86_64/",
                 })
            Assert.Contains(key, after);

        Assert.NotEqual(before, after);
    }

    [Fact]
    public void Saving_backs_the_original_up()
    {
        using var home = new TempAvdHome();
        home.Add("phone");
        var original = File.ReadAllText(home.ConfigPath("phone"));

        home.Store.SaveHardware("phone", new AvdHardware(4096, null, null, null, null, null, null, false));

        var backup = home.ConfigPath("phone") + ".emuwren.bak";
        Assert.True(File.Exists(backup));
        Assert.Equal(original, File.ReadAllText(backup));
    }

    [Fact]
    public void A_saved_config_reads_back_as_what_was_written()
    {
        using var home = new TempAvdHome();
        home.Add("phone");
        var hardware = new AvdHardware(4096, 512, 8, 1440, 3120, 560, "host", true);

        home.Store.SaveHardware("phone", hardware);

        Assert.Equal(hardware, home.Store.Load("phone")!.Hardware);
    }

    [Fact]
    public void Saving_invalid_hardware_throws_and_writes_nothing()
    {
        using var home = new TempAvdHome();
        home.Add("phone");
        var before = File.ReadAllText(home.ConfigPath("phone"));

        Assert.Throws<ArgumentException>(() => home.Store.SaveHardware(
            "phone", new AvdHardware(64, null, null, null, null, null, null, false)));

        Assert.Equal(before, File.ReadAllText(home.ConfigPath("phone")));
    }

    [Fact]
    public void Saving_to_an_unknown_avd_throws_legibly()
    {
        using var home = new TempAvdHome();

        var ex = Assert.Throws<InvalidOperationException>(() => home.Store.SaveHardware(
            "nope", new AvdHardware(2048, null, null, null, null, null, null, false)));
        Assert.Contains("no AVD called", ex.Message);
    }

    // --- The tool environment ---

    [Fact]
    public void The_tool_environment_points_the_emulator_at_this_stores_root()
    {
        // Without ANDROID_AVD_HOME, emulator.exe finds no AVDs at all on a stock Windows box: it looks
        // under ANDROID_AVD_HOME or HOME, and Windows sets neither.
        using var home = new TempAvdHome();

        Assert.Equal(home.Root, home.Store.ToolEnvironment[AvdStore.AvdHomeVar]);
    }
}
