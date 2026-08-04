using Emuwren.Core.Emulator;
using Emuwren.Core.Projects;

namespace Emuwren.Tests.Projects;

public class ProjectTests
{
    static ProjectEmulator Entry(string name)
        => new(name, name, "medium_phone", "system-images/android-34/google_apis/x86_64", "34", "x86_64",
            PlayStore: false, Hardware: new AvdHardware(2048, 228, 4, 1080, 2400, 420, "auto", false),
            Packages: ["system-images/android-34/google_apis/x86_64", "platforms/android-34"]);

    [Fact]
    public void Physical_name_is_the_project_prefix_plus_the_logical_name()
    {
        var project = Project.Empty("acme-web").WithEmulator(Entry("pixel_7_api34"));

        Assert.Equal("acme-web_pixel_7_api34", project.PhysicalName(project.Emulators[0]));
    }

    [Fact]
    public void Adding_a_new_emulator_appends_it()
    {
        var project = Project.Empty("acme").WithEmulator(Entry("a")).WithEmulator(Entry("b"));

        Assert.Equal(new[] { "a", "b" }, project.Emulators.Select(e => e.Name));
        Assert.Equal(Project.CurrentVersion, project.Version);
    }

    [Fact]
    public void Adding_the_same_logical_name_replaces_in_place_keeping_order()
    {
        var project = Project.Empty("acme")
            .WithEmulator(Entry("a"))
            .WithEmulator(Entry("b"))
            .WithEmulator(Entry("a") with { DisplayName = "A prime" });

        Assert.Equal(new[] { "a", "b" }, project.Emulators.Select(e => e.Name));
        Assert.Equal("A prime", project.Emulators.First(e => e.Name == "a").DisplayName);
    }

    [Fact]
    public void Removing_drops_the_named_emulator()
    {
        var project = Project.Empty("acme").WithEmulator(Entry("a")).WithEmulator(Entry("b"))
            .WithoutEmulator("a");

        Assert.Equal(new[] { "b" }, project.Emulators.Select(e => e.Name));
    }

    [Fact]
    public void Contains_and_matching_are_case_insensitive()
    {
        var project = Project.Empty("acme").WithEmulator(Entry("Medium"));

        Assert.True(project.Contains("medium"));
        Assert.Single(project.WithEmulator(Entry("medium")).Emulators);
    }

    [Theory]
    [InlineData("acme-web", true)]
    [InlineData("acme_web.2", true)]
    [InlineData("acme web", false)]   // space
    [InlineData("acme/web", false)]   // slash
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Project_name_validation_follows_the_avd_charset(string? name, bool valid)
        => Assert.Equal(valid, ProjectNames.IsValid(name));

    [Fact]
    public void Validate_throws_a_legible_message_for_a_bad_name()
    {
        var ex = Assert.Throws<ArgumentException>(() => ProjectNames.ValidateProjectName("acme web"));
        Assert.Contains("acme web", ex.Message);
    }
}
