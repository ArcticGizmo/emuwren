using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

/// <summary>
/// A throwaway AVD home laid out exactly like the real one — a <c>&lt;name&gt;.ini</c> pointer beside a
/// <c>&lt;name&gt;.avd\config.ini</c>. Real files, because <see cref="AvdStore"/>'s whole job is reading and
/// writing them and a fake filesystem would test the wrong thing.
/// </summary>
public sealed class TempAvdHome : IDisposable
{
    public TempAvdHome()
    {
        Root = Path.Combine(Path.GetTempPath(), "emuwren-avd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Store = new AvdStore(Root);
    }

    public string Root { get; }
    public AvdStore Store { get; }

    /// <summary>The config.ini of the real <c>medium_phone</c> AVD this project was developed against.</summary>
    public const string RealConfig = """
        AvdId=Medium_Phone
        PlayStore.enabled=true
        abi.type=x86_64
        avd.ini.displayname=Medium Phone
        avd.ini.encoding=UTF-8
        disk.dataPartition.size=6G
        fastboot.forceColdBoot=no
        hw.camera.back=virtualscene
        hw.cpu.arch=x86_64
        hw.cpu.ncore=4
        hw.device.hash2=MD5:2016577e1656e8e7c2adb0fac972beea
        hw.device.manufacturer=Generic
        hw.device.name=medium_phone
        hw.gpu.enabled=yes
        hw.gpu.mode=auto
        hw.lcd.density=420
        hw.lcd.height=2400
        hw.lcd.width=1080
        hw.ramSize=2048
        image.sysdir.1=system-images/android-36/google_apis_playstore/x86_64/
        sdcard.size=512M
        vm.heapSize=228
        """;

    /// <summary>Create an AVD on disk. Returns its <c>.avd</c> directory.</summary>
    public string Add(string name, string? config = null, string target = "android-36")
    {
        var directory = Path.Combine(Root, name + ".avd");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "config.ini"), config ?? RealConfig);

        // The pointer file, as the tools write it — note the mixed separators, which are genuinely there.
        File.WriteAllText(Path.Combine(Root, name + ".ini"),
            $"avd.ini.encoding=UTF-8{Environment.NewLine}" +
            $"path={directory}{Environment.NewLine}" +
            $"path.rel=avd/{name}.avd{Environment.NewLine}" +
            $"target={target}{Environment.NewLine}");

        return directory;
    }

    public string ConfigPath(string name) => Path.Combine(Root, name + ".avd", "config.ini");

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
        catch { /* a locked temp dir isn't a test failure */ }
    }
}
