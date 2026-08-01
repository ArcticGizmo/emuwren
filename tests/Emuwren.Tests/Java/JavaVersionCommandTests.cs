using Emuwren.Core.Java;

namespace Emuwren.Tests.Java;

public class JavaVersionCommandTests
{
    // Verbatim stderr from `java -version` on a real Temurin 17 install.
    static readonly string[] Temurin17 =
    [
        "openjdk version \"17.0.9\" 2023-10-17",
        "OpenJDK Runtime Environment Temurin-17.0.9+9 (build 17.0.9+9)",
        "OpenJDK 64-Bit Server VM Temurin-17.0.9+9 (build 17.0.9+9, mixed mode, sharing)",
    ];

    // ...and from a real Oracle JDK 8 install, which uses the 1.x version scheme.
    static readonly string[] Oracle8 =
    [
        "java version \"1.8.0_202\"",
        "Java(TM) SE Runtime Environment (build 1.8.0_202-b08)",
        "Java HotSpot(TM) 64-Bit Server VM (build 25.202-b08, mixed mode)",
    ];

    [Fact]
    public void Parses_a_real_temurin_17_banner()
    {
        var parsed = JavaVersionCommand.Parse(Temurin17);

        Assert.Equal("17.0.9", parsed.Version!.Display);
        Assert.Equal(17, parsed.Version.Feature);
        Assert.Equal("Eclipse Temurin", parsed.Vendor);
    }

    [Fact]
    public void Parses_a_real_oracle_8_banner()
    {
        var parsed = JavaVersionCommand.Parse(Oracle8);

        Assert.Equal(8, parsed.Version!.Feature);
        Assert.Equal("Oracle", parsed.Vendor);
    }

    [Fact]
    public void Takes_the_version_from_the_version_line_not_a_stray_quote()
    {
        // The JVM prints this to stderr when JAVA_TOOL_OPTIONS is set — a quoted value that isn't a version.
        var parsed = JavaVersionCommand.Parse(
        [
            "Picked up JAVA_TOOL_OPTIONS: \"-Dfile.encoding=UTF-8\"",
            "openjdk version \"21\" 2023-09-19",
        ]);

        Assert.Equal("21", parsed.Version!.Display);
    }

    [Fact]
    public void Nothing_parseable_comes_back_empty()
        => Assert.Null(JavaVersionCommand.Parse(["some unrelated noise"]).Version);
}
