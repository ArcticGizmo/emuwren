using Emuwren.App;
using Emuwren.App.ViewModels;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Projects;
using Emuwren.Tests.Emulator;

namespace Emuwren.Tests.App;

/// <summary>
/// The Projects page: create / open / export / forget / copy-in / import, all against real temp files and a
/// fake environment. The file pickers are stubbed to known paths so no dialog opens.
/// </summary>
public class ProjectsViewModelTests
{
    static (ProjectsViewModel Vm, TempStore Store) Build(TempAvdHome? home = null, string? sdkRoot = null)
    {
        var store = new TempStore();
        var editor = new FakeEnvironmentEditor().WithPath(@"C:\tools");
        if (sdkRoot is not null) editor.WithVariable(EnvironmentService.AndroidHomeVar, sdkRoot);

        var services = new AppServices(
            store.Root,
            new RecordingProcessRunner(),
            editor,
            new FakeFileProbe(),
            avdRoot: home?.Root);
        return (new ProjectsViewModel(services, new Navigator()), store);
    }

    const string ImagePath = "system-images/android-34/google_apis_playstore/x86_64";

    /// <summary>A project emulator backed by <see cref="ImagePath"/> and android-34.</summary>
    static ProjectEmulator ImageEntry(string name = "pixel_7_api34")
        => new(name, "Pixel 7", "medium_phone", ImagePath, "34", "x86_64",
            PlayStore: true, Hardware: new AvdHardware(2048, 256, 4, 1080, 2400, 420, "auto", false),
            Packages: [ImagePath, "platforms/android-34"]);

    /// <summary>A throwaway SDK root with the image and platform above installed on disk.</summary>
    sealed class TempSdk : IDisposable
    {
        public string Root { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "emuwren-sdk-" + Guid.NewGuid().ToString("N"));

        public TempSdk(bool withImage = true, bool withPlatform = true)
        {
            if (withImage)
            {
                var dir = System.IO.Path.Combine(Root, "system-images", "android-34", "google_apis_playstore", "x86_64");
                Directory.CreateDirectory(dir);
                File.WriteAllText(System.IO.Path.Combine(dir, "source.properties"), "Pkg.Revision=1");
            }
            if (withPlatform)
                Directory.CreateDirectory(System.IO.Path.Combine(Root, "platforms", "android-34"));
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    /// <summary>A throwaway project-file path; deleted on dispose.</summary>
    sealed class TempFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "emuwren-proj-" + Guid.NewGuid().ToString("N"), "emuwren.json");

        public void Dispose()
        {
            try { var dir = System.IO.Path.GetDirectoryName(Path)!; if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch { }
        }
    }

    // Reload happens on activation; drive it explicitly in tests.
    static void Activate(ProjectsViewModel vm) => vm.IsActive = true;

    [Fact]
    public async Task Creating_a_project_writes_the_file_and_remembers_it()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            Activate(vm);
            vm.PickSaveFile = _ => Task.FromResult<string?>(file.Path);

            vm.BeginCreateCommand.Execute(null);
            vm.NewName = "acme-web";
            await vm.CreateCommand.ExecuteAsync(null);

            // Written to disk with the right name…
            var onDisk = ProjectStore.Read(file.Path);
            Assert.NotNull(onDisk);
            Assert.Equal("acme-web", onDisk!.Name);

            // …remembered in the list and selected…
            Assert.Contains(vm.Projects, p => p.Name == "acme-web");
            Assert.Equal("acme-web", vm.Selected?.Name);
            Assert.False(vm.MessageIsError);

            // …and persisted across a fresh page (same store).
            var vm2 = new ProjectsViewModel(
                new AppServices(store.Root, new RecordingProcessRunner(),
                    new FakeEnvironmentEditor().WithPath(@"C:\tools"), new FakeFileProbe()),
                new Navigator());
            vm2.IsActive = true;
            Assert.Contains(vm2.Projects, p => p.Name == "acme-web");
        }
    }

    [Fact]
    public async Task An_invalid_project_name_fails_without_opening_the_picker()
    {
        var (vm, store) = Build();
        using (store)
        {
            Activate(vm);
            var pickerCalled = false;
            vm.PickSaveFile = _ => { pickerCalled = true; return Task.FromResult<string?>(null); };

            vm.BeginCreateCommand.Execute(null);
            vm.NewName = "not a name";
            await vm.CreateCommand.ExecuteAsync(null);

            Assert.True(vm.MessageIsError);
            Assert.False(pickerCalled);
            Assert.Empty(vm.Projects);
        }
    }

    [Fact]
    public async Task Cancelling_the_save_picker_creates_nothing()
    {
        var (vm, store) = Build();
        using (store)
        {
            Activate(vm);
            vm.PickSaveFile = _ => Task.FromResult<string?>(null);

            vm.BeginCreateCommand.Execute(null);
            vm.NewName = "acme-web";
            await vm.CreateCommand.ExecuteAsync(null);

            Assert.Empty(vm.Projects);
        }
    }

    [Fact]
    public async Task Opening_an_existing_project_remembers_and_selects_it()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            ProjectStore.Write(file.Path, Project.Empty("checkout-svc"));
            Activate(vm);
            vm.PickOpenFile = () => Task.FromResult<string?>(file.Path);

            await vm.OpenCommand.ExecuteAsync(null);

            Assert.Equal("checkout-svc", vm.Selected?.Name);
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public async Task The_select_prompt_hides_once_a_project_is_selected()
    {
        // Guards against the hint rendering in the same panel behind the selected project's detail.
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            ProjectStore.Write(file.Path, Project.Empty("acme-web"));
            vm.PickOpenFile = () => Task.FromResult<string?>(file.Path);
            Activate(vm);
            await vm.OpenCommand.ExecuteAsync(null);

            Assert.True(vm.HasSelection);
            Assert.False(vm.ShowSelectPrompt);
        }
    }

    [Fact]
    public async Task Opening_a_non_project_file_reports_an_error()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file.Path)!);
            File.WriteAllText(file.Path, "not json {");
            Activate(vm);
            vm.PickOpenFile = () => Task.FromResult<string?>(file.Path);

            await vm.OpenCommand.ExecuteAsync(null);

            Assert.True(vm.MessageIsError);
            Assert.Empty(vm.Projects);
        }
    }

    [Fact]
    public async Task Forgetting_a_project_drops_it_from_the_list_but_leaves_the_file()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            ProjectStore.Write(file.Path, Project.Empty("acme-web"));
            vm.PickOpenFile = () => Task.FromResult<string?>(file.Path);
            Activate(vm);
            await vm.OpenCommand.ExecuteAsync(null);

            var item = Assert.Single(vm.Projects);
            vm.ForgetCommand.Execute(item);

            Assert.Empty(vm.Projects);
            Assert.True(File.Exists(file.Path)); // the file itself is untouched
        }
    }

    // --- Copy devices into a project (M3) ---

    [Fact]
    public async Task Copying_a_device_in_creates_a_prefixed_avd_adds_it_to_the_file_and_keeps_the_source()
    {
        using var home = new TempAvdHome();
        home.Add("pixel_7_api34"); // the device we already have
        var (vm, store) = Build(home);
        using var file = new TempFile();
        using (store)
        {
            ProjectStore.Write(file.Path, Project.Empty("acme-web"));
            vm.PickOpenFile = () => Task.FromResult<string?>(file.Path);
            Activate(vm);
            await vm.OpenCommand.ExecuteAsync(null);

            vm.BeginCopyInCommand.Execute(null);
            var candidate = Assert.Single(vm.AvailableAvds);
            candidate.IsChecked = true;
            await vm.ConfirmCopyInCommand.ExecuteAsync(null);

            // The prefixed AVD exists on disk, the source is untouched.
            Assert.NotNull(home.Store.Load("acme-web_pixel_7_api34"));
            Assert.NotNull(home.Store.Load("pixel_7_api34"));

            // The recipe was written into the project file under the logical name.
            var onDisk = ProjectStore.Read(file.Path)!;
            var entry = Assert.Single(onDisk.Emulators);
            Assert.Equal("pixel_7_api34", entry.Name);
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public async Task Copying_the_same_device_twice_reports_the_collision_and_writes_no_duplicate()
    {
        using var home = new TempAvdHome();
        home.Add("pixel_7_api34");
        var (vm, store) = Build(home);
        using var file = new TempFile();
        using (store)
        {
            ProjectStore.Write(file.Path, Project.Empty("acme-web"));
            vm.PickOpenFile = () => Task.FromResult<string?>(file.Path);
            Activate(vm);
            await vm.OpenCommand.ExecuteAsync(null);

            // First copy succeeds.
            vm.BeginCopyInCommand.Execute(null);
            vm.AvailableAvds.Single().IsChecked = true;
            await vm.ConfirmCopyInCommand.ExecuteAsync(null);

            // Second copy of the same source collides on the prefixed name.
            vm.BeginCopyInCommand.Execute(null);
            vm.AvailableAvds.Single(a => a.Name == "pixel_7_api34").IsChecked = true;
            await vm.ConfirmCopyInCommand.ExecuteAsync(null);

            Assert.True(vm.MessageIsError);
            Assert.Contains("already exists", vm.Message);
            // Still exactly one emulator recorded.
            Assert.Single(ProjectStore.Read(file.Path)!.Emulators);
        }
    }

    // --- Define an emulator (no AVD, no download) ---

    [Fact]
    public async Task Defining_an_emulator_adds_a_recipe_without_creating_an_avd_or_downloading()
    {
        using var home = new TempAvdHome();
        // No SDK root: nothing installed, no CLI reachable — defining must still work.
        var (vm, store) = Build(home);
        using var file = new TempFile();
        using (store)
        {
            await OpenProject(vm, file.Path, Project.Empty("acme-web"));

            vm.BeginDefineCommand.Execute(null); // sets device + api defaults
            vm.DefineApi = "35";                 // an API we don't have
            vm.DefineVariant = "google_apis";
            vm.DefineAbi = "x86_64";
            vm.DefineName = "pixel_api35";
            await vm.ConfirmDefineCommand.ExecuteAsync(null);

            // Recorded in the file…
            var onDisk = ProjectStore.Read(file.Path)!;
            var entry = Assert.Single(onDisk.Emulators);
            Assert.Equal("pixel_api35", entry.Name);
            Assert.Equal("system-images/android-35/google_apis/x86_64", entry.SystemImage);
            Assert.Contains("platforms/android-35", entry.Packages);

            // …but nothing was created on disk and nothing downloaded.
            Assert.Empty(home.Store.List());
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public async Task Defining_with_a_bad_api_fails_and_adds_nothing()
    {
        using var home = new TempAvdHome();
        var (vm, store) = Build(home);
        using var file = new TempFile();
        using (store)
        {
            await OpenProject(vm, file.Path, Project.Empty("acme-web"));

            vm.BeginDefineCommand.Execute(null);
            vm.DefineApi = "not an api";
            vm.DefineName = "x";
            await vm.ConfirmDefineCommand.ExecuteAsync(null);

            Assert.True(vm.MessageIsError);
            Assert.Empty(ProjectStore.Read(file.Path)!.Emulators);
        }
    }

    [Fact]
    public async Task The_api_dropdown_is_sourced_from_the_scraped_level_cache()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            // The cache a package fetch writes (see SdkService.List).
            new Core.Sdk.ApiLevelStore(new Core.Store.EmuwrenPaths(store.Root)).Write(["35", "33"]);

            await OpenProject(vm, file.Path, Project.Empty("acme-web"));
            vm.BeginDefineCommand.Execute(null);

            // Exactly the cached levels — not the static fallback (which would include 36).
            Assert.Equal(new[] { "35", "33" }, vm.ApiLevels);
        }
    }

    [Fact]
    public async Task Editing_an_emulator_updates_its_recipe_in_the_file()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            await OpenProject(vm, file.Path, Project.Empty("acme-web").WithEmulator(ImageEntry()));

            var row = vm.Selected!.Emulators.Single();
            vm.BeginEditCommand.Execute(row);
            Assert.True(vm.DefineIsEdit);
            vm.DefineRamText = "4096";
            await vm.ConfirmDefineCommand.ExecuteAsync(null);

            var entry = Assert.Single(ProjectStore.Read(file.Path)!.Emulators);
            Assert.Equal("pixel_7_api34", entry.Name);
            Assert.Equal(4096, entry.Hardware.RamMb);
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public async Task Renaming_in_the_editor_replaces_the_entry_rather_than_duplicating_it()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            await OpenProject(vm, file.Path, Project.Empty("acme-web").WithEmulator(ImageEntry("old_name")));

            vm.BeginEditCommand.Execute(vm.Selected!.Emulators.Single());
            vm.DefineName = "new_name";
            await vm.ConfirmDefineCommand.ExecuteAsync(null);

            var entry = Assert.Single(ProjectStore.Read(file.Path)!.Emulators);
            Assert.Equal("new_name", entry.Name);
        }
    }

    [Fact]
    public async Task Removing_an_emulator_drops_it_from_the_file()
    {
        var (vm, store) = Build();
        using var file = new TempFile();
        using (store)
        {
            await OpenProject(vm, file.Path,
                Project.Empty("acme-web").WithEmulator(ImageEntry("a")).WithEmulator(ImageEntry("b")));

            var rowA = vm.Selected!.Emulators.First(r => r.Logical == "a");
            await vm.RemoveEmulatorCommand.ExecuteAsync(rowA);

            Assert.Equal(new[] { "b" }, ProjectStore.Read(file.Path)!.Emulators.Select(e => e.Name));
        }
    }

    // --- Import / reconcile (M4) ---

    static async Task OpenProject(ProjectsViewModel vm, string path, Project project)
    {
        ProjectStore.Write(path, project);
        vm.PickOpenFile = () => Task.FromResult<string?>(path);
        vm.IsActive = true;
        await vm.OpenCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Importing_creates_missing_devices_when_their_packages_are_present()
    {
        using var home = new TempAvdHome();
        using var sdk = new TempSdk(); // image + platform already installed
        var (vm, store) = Build(home, sdk.Root);
        using var file = new TempFile();
        using (store)
        {
            await OpenProject(vm, file.Path, Project.Empty("acme-web").WithEmulator(ImageEntry()));

            await vm.BeginImportCommand.ExecuteAsync(null);
            Assert.True(vm.IsImporting);
            Assert.Empty(vm.ImportPreview!.Install);   // nothing to download
            Assert.Single(vm.ImportPreview.Create);

            await vm.ConfirmImportCommand.ExecuteAsync(null);

            Assert.NotNull(home.Store.Load("acme-web_pixel_7_api34"));
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public async Task Importing_leaves_a_matching_device_alone()
    {
        using var home = new TempAvdHome();
        using var sdk = new TempSdk();
        var (vm, store) = Build(home, sdk.Root);
        using var file = new TempFile();
        using (store)
        {
            var project = Project.Empty("acme-web").WithEmulator(ImageEntry());
            // The device already exists and matches the recipe.
            new ProjectMaterializer(home.Store).Create(project, project.Emulators[0]);

            await OpenProject(vm, file.Path, project);
            await vm.BeginImportCommand.ExecuteAsync(null);

            Assert.False(vm.ImportPreview!.HasWork);   // nothing to install, nothing to create
            Assert.Empty(vm.ImportPreview.Create);
            Assert.Equal(1, vm.ImportPreview.MatchCount);
        }
    }

    [Fact]
    public async Task Importing_notifies_state_changed_so_the_emulators_list_refreshes()
    {
        using var home = new TempAvdHome();
        using var sdk = new TempSdk();
        var store = new TempStore();
        var editor = new FakeEnvironmentEditor().WithPath(@"C:\tools")
            .WithVariable(EnvironmentService.AndroidHomeVar, sdk.Root);
        var services = new AppServices(
            store.Root, new RecordingProcessRunner(), editor, new FakeFileProbe(), avdRoot: home.Root);
        var vm = new ProjectsViewModel(services, new Navigator());
        using var file = new TempFile();
        using (store)
        {
            var notified = false;
            services.StateChanged += () => notified = true;

            await OpenProject(vm, file.Path, Project.Empty("acme-web").WithEmulator(ImageEntry()));
            await vm.BeginImportCommand.ExecuteAsync(null);
            await vm.ConfirmImportCommand.ExecuteAsync(null);

            Assert.NotNull(home.Store.Load("acme-web_pixel_7_api34")); // it really created the device…
            Assert.True(notified);                                     // …and announced the change.
        }
    }

    [Fact]
    public async Task Importing_refuses_to_download_before_the_sdk_is_set_up()
    {
        using var home = new TempAvdHome();
        // No SDK root → the image isn't installed → a download is required, but nothing can download it.
        var (vm, store) = Build(home);
        using var file = new TempFile();
        using (store)
        {
            await OpenProject(vm, file.Path, Project.Empty("acme-web").WithEmulator(ImageEntry()));

            await vm.BeginImportCommand.ExecuteAsync(null);
            Assert.True(vm.ImportPreview!.HasInstall);

            await vm.ConfirmImportCommand.ExecuteAsync(null);

            Assert.True(vm.MessageIsError);
            Assert.Null(home.Store.Load("acme-web_pixel_7_api34")); // nothing created
        }
    }

    [Fact]
    public void A_missing_file_loads_as_an_unhealthy_item_rather_than_vanishing()
    {
        var (_, store) = Build();
        using (store)
        {
            // Point the store at a path that doesn't exist, then activate a page over it.
            var services = new AppServices(store.Root, new RecordingProcessRunner(),
                new FakeEnvironmentEditor().WithPath(@"C:\tools"), new FakeFileProbe());
            var missing = System.IO.Path.Combine(store.Root, "gone", "emuwren.json");
            var s = services.Settings.Get();
            s.KnownProjects = [missing];
            services.Settings.Save(s);

            var vm = new ProjectsViewModel(services, new Navigator());
            vm.IsActive = true;

            var item = Assert.Single(vm.Projects);
            Assert.False(item.IsHealthy);
            Assert.NotNull(item.Error);
        }
    }
}
