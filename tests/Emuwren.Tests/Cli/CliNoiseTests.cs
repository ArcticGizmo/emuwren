using Emuwren.Core.Cli;

namespace Emuwren.Tests.Cli;

public class CliNoiseTests
{
    /// <summary>
    /// Verbatim stderr from a successful <c>android sdk list</c> on a machine behind a TLS-inspecting
    /// proxy. Every one of these lines must be swallowed, or every successful action in Emuwren would
    /// report a certificate error.
    /// </summary>
    static readonly string[] RealNoise =
    [
        "Error: Failure publishing analytics, unable to connect to server",
        "Error: (certificate_unknown) PKIX path building failed: sun.security.provider.certpath.SunCertPathBuilderException: unable to find valid certification path to requested target",
    ];

    [Fact]
    public void Recognises_the_analytics_and_certificate_noise_it_actually_emits()
        => Assert.All(RealNoise, line => Assert.True(CliNoise.IsNoise(line), line));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_lines_are_noise(string line) => Assert.True(CliNoise.IsNoise(line));

    [Theory]
    [InlineData("Error: package platforms/android-99 not found")]
    [InlineData("Warning: license not accepted")]
    [InlineData("Failed to download system image")]
    public void A_real_diagnostic_is_not_noise(string line) => Assert.False(CliNoise.IsNoise(line));

    [Fact]
    public void Strip_keeps_real_diagnostics_and_their_order()
    {
        string[] lines =
        [
            RealNoise[0],
            "Error: package platforms/android-99 not found",
            RealNoise[1],
            "Aborting.",
        ];

        Assert.Equal(["Error: package platforms/android-99 not found", "Aborting."], CliNoise.Strip(lines));
    }

    [Fact]
    public void Matching_is_case_insensitive()
        => Assert.True(CliNoise.IsNoise("error: FAILURE PUBLISHING ANALYTICS, unable to connect"));

    [Fact]
    public void Noise_is_recognised_even_when_the_cli_prefixes_it()
    {
        // The tool has been seen to wrap and re-prefix these; match on the fragment, not the whole line.
        Assert.True(CliNoise.IsNoise("  [warn] something something PKIX path building failed"));
    }
}
