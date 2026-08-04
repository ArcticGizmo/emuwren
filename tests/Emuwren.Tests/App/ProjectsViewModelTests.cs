using Emuwren.App;
using Emuwren.App.ViewModels;
using Emuwren.Core.Projects;
using Emuwren.Tests.Emulator;

namespace Emuwren.Tests.App;

/// <summary>
/// The Projects page: create / open / export / forget / copy-in, all against real temp files and a fake
/// environment. The file pickers are stubbed to known paths so no dialog opens.
/// </summary>
public class ProjectsViewModelTests
{
    static (ProjectsViewModel Vm, TempStore Store) Build(TempAvdHome? home = null)
    {
        var store = new TempStore();
        var services = new AppServices(
            store.Root,
            new RecordingProcessRunner(),
            new FakeEnvironmentEditor().WithPath(@"C:\tools"),
            new FakeFileProbe(),
            avdRoot: home?.Root);
        return (new ProjectsViewModel(services, new Navigator()), store);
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
