using Emuwren.Core.Emulator;
using Emuwren.Core.Projects;

namespace Emuwren.Tests.Projects;

public class ProjectReconcilerTests
{
    const string Image = "system-images/android-34/google_apis_playstore/x86_64";

    static ProjectEmulator Entry(string name = "pixel_7_api34", string image = Image)
        => new(name, "Pixel 7", "medium_phone", image, "34", "x86_64",
            PlayStore: true, Hardware: new AvdHardware(2048, 256, 4, 1080, 2400, 420, "auto", false),
            Packages: [image, "platforms/android-34"]);

    static Project Project(params ProjectEmulator[] emulators)
    {
        var p = Emuwren.Core.Projects.Project.Empty("acme-web");
        foreach (var e in emulators) p = p.WithEmulator(e);
        return p;
    }

    static AvdInfo Avd(string name, string image = Image, AvdHardware? hardware = null)
        => new(name, name, "android-34", "x86_64", image + "/", "medium_phone", true,
            hardware ?? new AvdHardware(2048, 256, 4, 1080, 2400, 420, "auto", false),
            $@"C:\avd\{name}.avd");

    static IReadOnlySet<string> Installed(params string[] paths) =>
        new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_fresh_machine_needs_every_package_and_creates_every_device()
    {
        var plan = ProjectReconciler.Plan(Project(Entry()), Installed(), []);

        Assert.Equal(new[] { Image, "platforms/android-34" }, plan.PackagesToInstall);
        var create = Assert.Single(plan.ToCreate);
        Assert.Equal("acme-web_pixel_7_api34", create.PhysicalName);
        Assert.True(plan.HasWork);
    }

    [Fact]
    public void Packages_are_de_duplicated_across_emulators()
    {
        // Two emulators on the same image + platform → each package listed once.
        var plan = ProjectReconciler.Plan(Project(Entry("a"), Entry("b")), Installed(), []);

        Assert.Equal(new[] { Image, "platforms/android-34" }, plan.Packages.Select(p => p.Path));
    }

    [Fact]
    public void An_installed_package_is_not_scheduled_for_install()
    {
        var plan = ProjectReconciler.Plan(Project(Entry()), Installed(Image, "platforms/android-34"), []);

        Assert.Empty(plan.PackagesToInstall);
    }

    [Fact]
    public void An_existing_matching_avd_is_left_alone()
    {
        var plan = ProjectReconciler.Plan(
            Project(Entry()),
            Installed(Image, "platforms/android-34"),
            [Avd("acme-web_pixel_7_api34")]);

        Assert.Empty(plan.ToCreate);
        Assert.Equal(1, plan.MatchCount);
        Assert.False(plan.HasWork);
    }

    [Fact]
    public void An_existing_divergent_avd_is_flagged_but_not_scheduled_for_creation()
    {
        // Same name, different RAM → differs, reported, never overwritten.
        var plan = ProjectReconciler.Plan(
            Project(Entry()),
            Installed(Image, "platforms/android-34"),
            [Avd("acme-web_pixel_7_api34",
                hardware: new AvdHardware(4096, 256, 4, 1080, 2400, 420, "auto", false))]);

        Assert.Empty(plan.ToCreate);
        var diff = Assert.Single(plan.Divergent);
        Assert.Contains("RAM", diff.Difference);
        Assert.False(plan.HasWork); // nothing to install, nothing to create — only a review item
    }

    [Fact]
    public void Unspecified_recipe_fields_are_not_treated_as_differences()
    {
        // The recipe pins no heap (null); the actual AVD having one isn't a difference.
        var recipe = Entry() with { Hardware = new AvdHardware(2048, null, 4, 1080, 2400, 420, "auto", false) };
        var plan = ProjectReconciler.Plan(
            Project(recipe),
            Installed(Image, "platforms/android-34"),
            [Avd("acme-web_pixel_7_api34",
                hardware: new AvdHardware(2048, 999, 4, 1080, 2400, 420, "auto", false))]);

        Assert.Equal(1, plan.MatchCount);
        Assert.Empty(plan.Divergent);
    }
}
