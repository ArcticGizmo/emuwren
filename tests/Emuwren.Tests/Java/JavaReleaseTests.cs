using Emuwren.Core.Java;

namespace Emuwren.Tests.Java;

public class JavaReleaseTests
{
    // A verbatim (trimmed) release file from a real Eclipse Temurin 17 install.
    const string Temurin17 =
        """
        IMPLEMENTOR="Eclipse Adoptium"
        IMPLEMENTOR_VERSION="Temurin-17.0.9+9"
        JAVA_RUNTIME_VERSION="17.0.9+9"
        JAVA_VERSION="17.0.9"
        JAVA_VERSION_DATE="2023-10-17"
        OS_ARCH="x86_64"
        OS_NAME="Windows"
        """;

    [Fact]
    public void Reads_version_and_vendor_from_a_real_temurin_release()
    {
        var release = JavaRelease.Parse(Temurin17);

        Assert.Equal("17.0.9", release.Version!.Display);
        Assert.Equal(17, release.Version.Feature);
        Assert.Equal("Eclipse Temurin", release.Vendor);
    }

    [Fact]
    public void Reads_a_legacy_oracle_8_release()
    {
        var release = JavaRelease.Parse(
            """
            JAVA_VERSION="1.8.0_202"
            OS_NAME="Windows"
            """);

        Assert.Equal(8, release.Version!.Feature);
    }

    [Fact]
    public void An_unrecognised_implementor_is_kept_verbatim()
    {
        var release = JavaRelease.Parse(
            """
            IMPLEMENTOR="Some New Vendor"
            JAVA_VERSION="21"
            """);

        Assert.Equal("Some New Vendor", release.Vendor);
        Assert.Equal(21, release.Version!.Feature);
    }

    [Fact]
    public void A_missing_java_version_line_leaves_the_version_null()
        => Assert.Null(JavaRelease.Parse("""OS_NAME="Windows" """).Version);

    [Fact]
    public void Empty_or_null_is_empty()
    {
        Assert.Equal(JavaRelease.Empty, JavaRelease.Parse(null));
        Assert.Equal(JavaRelease.Empty, JavaRelease.Parse("   "));
    }
}
