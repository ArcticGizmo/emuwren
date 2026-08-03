using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class SystemImageStoreTests : IDisposable
{
    readonly string _sdk = Path.Combine(Path.GetTempPath(), "emuwren-sdk-" + Guid.NewGuid().ToString("N"));

    /// <summary>Lay down an installed image: the leaf dir plus the source.properties that marks it present.</summary>
    void Install(string api, string variant, string abi)
    {
        var dir = Path.Combine(_sdk, "system-images", api, variant, abi);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "source.properties"), "Pkg.Revision=1");
    }

    SystemImageStore Store() => new(() => _sdk);

    [Fact]
    public void Finds_installed_images()
    {
        Install("android-36", "google_apis_playstore", "x86_64");
        Install("android-25", "google_apis", "x86_64");

        var images = Store().List();

        Assert.Equal(2, images.Count);
        Assert.Contains(images, i => i is { ApiLabel: "36", Variant: "google_apis_playstore" });
        // Newest API leads.
        Assert.Equal("36", images[0].ApiLabel);
    }

    [Fact]
    public void A_directory_without_source_properties_isnt_counted()
    {
        // A half-removed or empty leaf directory is not an installed image.
        Directory.CreateDirectory(Path.Combine(_sdk, "system-images", "android-36", "google_apis", "x86_64"));

        Assert.Empty(Store().List());
    }

    [Fact]
    public void No_sdk_root_or_no_tree_yields_nothing()
    {
        Assert.Empty(new SystemImageStore(() => null).List());
        Assert.Empty(Store().List()); // _sdk exists as a path string but the tree doesn't
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_sdk)) Directory.Delete(_sdk, recursive: true); }
        catch { /* a locked temp dir isn't a test failure */ }
    }
}
