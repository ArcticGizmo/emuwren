using Emuwren.Core.Emulator;
using Emuwren.Core.Projects;

namespace Emuwren.Tests.Projects;

/// <summary>
/// Real files in a throwaway temp path — the store's whole job is reading and writing them, so a fake
/// filesystem would test the wrong thing.
/// </summary>
public class ProjectStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "emuwren-project-" + Guid.NewGuid().ToString("N"));

    string At(string name) => Path.Combine(_dir, name);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    static ProjectEmulator Entry(string name = "pixel_7_api34")
        => new(name, "Pixel 7", "pixel_7", "system-images/android-34/google_apis/x86_64", "34", "x86_64",
            PlayStore: true, Hardware: new AvdHardware(2048, 228, 4, 1080, 2400, 420, "auto", false),
            Packages: ["system-images/android-34/google_apis/x86_64", "platforms/android-34"]);

    [Fact]
    public void Round_trips_a_project()
    {
        var path = At("emuwren.json");
        ProjectStore.Write(path, Project.Empty("acme-web").WithEmulator(Entry()));

        var read = ProjectStore.Read(path)!;

        Assert.Equal("acme-web", read.Name);
        var device = Assert.Single(read.Emulators);
        Assert.Equal("pixel_7_api34", device.Name);
        Assert.Equal(2048, device.Hardware.RamMb);
        Assert.Equal(new[] { "system-images/android-34/google_apis/x86_64", "platforms/android-34" },
            device.Packages);
    }

    [Fact]
    public void Writes_the_project_name_under_the_project_key_and_camel_cases_the_rest()
    {
        var path = At("emuwren.json");
        ProjectStore.Write(path, Project.Empty("acme-web").WithEmulator(Entry()));

        var text = File.ReadAllText(path);
        Assert.Contains("\"project\": \"acme-web\"", text);  // the documented top-level key
        Assert.Contains("\"displayName\":", text);           // camelCase, not PascalCase
        Assert.Contains("\"ramMb\":", text);                 // hardware follows the same policy
    }

    [Fact]
    public void A_missing_file_reads_as_null()
        => Assert.Null(ProjectStore.Read(At("nope.json")));

    [Fact]
    public void A_non_project_file_reads_as_null_rather_than_throwing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(At("junk.json"), "not json at all {");

        Assert.Null(ProjectStore.Read(At("junk.json")));
    }

    [Fact]
    public void A_json_object_without_a_project_name_reads_as_null()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(At("nameless.json"), "{ \"version\": 1, \"emulators\": [] }");

        Assert.Null(ProjectStore.Read(At("nameless.json")));
    }

    [Fact]
    public void A_project_without_an_emulators_array_reads_as_an_empty_set()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(At("empty.json"), "{ \"version\": 1, \"project\": \"acme\" }");

        var read = ProjectStore.Read(At("empty.json"))!;
        Assert.Equal("acme", read.Name);
        Assert.Empty(read.Emulators);
    }
}
