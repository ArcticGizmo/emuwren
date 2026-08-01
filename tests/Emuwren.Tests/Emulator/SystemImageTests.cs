using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class SystemImageTests
{
    [Theory]
    [InlineData("system-images/android-36/google_apis_playstore/x86_64", "36", "google_apis_playstore", "x86_64")]
    [InlineData("system-images/android-25/google_apis/x86", "25", "google_apis", "x86")]
    [InlineData("system-images/android-CANARY/default/arm64-v8a", "CANARY", "default", "arm64-v8a")]
    public void Parses_the_facets_out_of_the_path(string path, string api, string variant, string abi)
    {
        var image = SystemImage.FromPath(path)!;

        Assert.Equal(api, image.ApiLabel);
        Assert.Equal(variant, image.Variant);
        Assert.Equal(abi, image.Abi);
    }

    [Fact]
    public void Accepts_the_legacy_semicolon_spelling()
    {
        var image = SystemImage.FromPath("system-images;android-36;google_apis;x86_64")!;

        Assert.Equal("36", image.ApiLabel);
        Assert.Equal("google_apis", image.Variant);
        // Normalised to the CLI's slash spelling.
        Assert.Equal("system-images/android-36/google_apis/x86_64", image.Path);
    }

    [Fact]
    public void SysDir_keeps_the_trailing_slash_the_emulator_expects()
    {
        var image = SystemImage.FromPath("system-images/android-36/google_apis/x86_64")!;

        Assert.Equal("system-images/android-36/google_apis/x86_64/", image.SysDir);
        Assert.Equal("android-36", image.Target);
    }

    [Theory]
    [InlineData("x86_64", "x86_64")]
    [InlineData("arm64-v8a", "arm64")]
    [InlineData("armeabi-v7a", "arm")]
    public void Derives_the_cpu_arch_from_the_abi(string abi, string arch)
    {
        var image = SystemImage.FromPath($"system-images/android-36/default/{abi}")!;

        Assert.Equal(arch, image.CpuArch);
    }

    [Fact]
    public void Only_a_playstore_variant_enables_the_play_store()
    {
        Assert.True(SystemImage.FromPath("system-images/android-36/google_apis_playstore/x86_64")!.PlayStore);
        Assert.False(SystemImage.FromPath("system-images/android-36/google_apis/x86_64")!.PlayStore);
    }

    [Theory]
    [InlineData("system-images/android-36/google_apis/x86_64/extra")]  // too many segments
    [InlineData("platforms/android-36")]                                // not a system image
    [InlineData("system-images/oops/google_apis/x86_64")]              // no android- api
    [InlineData("")]
    [InlineData(null)]
    public void Non_system_image_paths_are_rejected(string? path)
        => Assert.Null(SystemImage.FromPath(path));
}
