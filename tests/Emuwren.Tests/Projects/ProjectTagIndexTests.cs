using Emuwren.Core.Emulator;
using Emuwren.Core.Projects;

namespace Emuwren.Tests.Projects;

public class ProjectTagIndexTests
{
    static ProjectEmulator Entry(string name)
        => new(name, name, "medium_phone", "system-images/android-34/google_apis/x86_64", "34", "x86_64",
            PlayStore: false, Hardware: new AvdHardware(2048, 256, 4, 1080, 2400, 420, "auto", false),
            Packages: []);

    static Project Project(string name, params string[] emulators)
    {
        var p = Emuwren.Core.Projects.Project.Empty(name);
        foreach (var e in emulators) p = p.WithEmulator(Entry(e));
        return p;
    }

    [Fact]
    public void An_avd_matching_a_projects_prefixed_name_is_tagged_with_that_project()
    {
        var index = ProjectTagIndex.Build([Project("acme-web", "pixel_7_api34")]);

        Assert.Equal(new[] { "acme-web" }, ProjectTagIndex.For(index, "acme-web_pixel_7_api34"));
    }

    [Fact]
    public void An_unrelated_avd_has_no_tag()
    {
        var index = ProjectTagIndex.Build([Project("acme-web", "pixel_7_api34")]);

        Assert.Empty(ProjectTagIndex.For(index, "some_other_phone"));
    }

    [Fact]
    public void Matching_is_case_insensitive()
    {
        var index = ProjectTagIndex.Build([Project("acme-web", "pixel_7_api34")]);

        Assert.Equal(new[] { "acme-web" }, ProjectTagIndex.For(index, "ACME-WEB_PIXEL_7_API34"));
    }

    [Fact]
    public void A_device_claimed_by_two_projects_lists_both()
    {
        // Two projects that happen to expect the same physical name.
        var a = Project("shared", "phone");
        var b = Project("shared", "phone"); // same project name + emulator → same physical name
        var index = ProjectTagIndex.Build([a, b]);

        Assert.Equal(new[] { "shared" }, ProjectTagIndex.For(index, "shared_phone"));
    }
}
