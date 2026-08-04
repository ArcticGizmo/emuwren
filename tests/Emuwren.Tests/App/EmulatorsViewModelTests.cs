using Emuwren.App;
using Emuwren.App.ViewModels;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Processes;
using Emuwren.Tests.Emulator;

namespace Emuwren.Tests.App;

/// <summary>
/// Deleting an AVD, which destroys its disk images and user data and can't be undone. Everything here runs
/// against a <see cref="TempAvdHome"/> and a recording runner — no real device is ever touched, and no
/// real CLI is ever run.
/// </summary>
public class EmulatorsViewModelTests
{
    const string ToolsDir = @"C:\tools";
    const string CliExe = @"C:\tools\android.exe";

    static (EmulatorsViewModel Vm, RecordingProcessRunner Process, TempAvdHome Home, TempStore Store) Build(
        string? sdkRoot = null)
    {
        var home = new TempAvdHome();
        var store = new TempStore();
        var process = new RecordingProcessRunner();

        // The CLI has to be findable, or every command fails as "not installed" before it does anything the
        // test is actually about. An SDK root is only needed by the tests that list installed images.
        var editor = new FakeEnvironmentEditor().WithPath(ToolsDir);
        if (sdkRoot is not null) editor.WithVariable(EnvironmentService.AndroidHomeVar, sdkRoot);

        var services = new AppServices(
            store.Root,
            process,
            editor,
            new FakeFileProbe().WithFile(CliExe),
            avdRoot: home.Root);

        return (new EmulatorsViewModel(services, new Navigator()), process, home, store);
    }

    /// <summary>A throwaway SDK root with one installed system image the create form can offer.</summary>
    sealed class TempSdk : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "emuwren-sdk-" + Guid.NewGuid().ToString("N"));

        public TempSdk(string image = "android-36/google_apis_playstore/x86_64")
        {
            var dir = Path.Combine(Root, "system-images", image.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "source.properties"), "Pkg.Revision=1");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    /// <summary>Refresh the list and wait for it, then select <paramref name="name"/>.</summary>
    static async Task Select(EmulatorsViewModel vm, string name)
    {
        await vm.RefreshCommand.ExecuteAsync(null);
        for (var i = 0; i < 400 && vm.IsRefreshing; i++) await Task.Delay(10);

        vm.Selected = vm.Avds.FirstOrDefault(a => a.Name == name);
        Assert.NotNull(vm.Selected);
    }

    static bool Removed(RecordingProcessRunner process, string name)
        => process.Calls.Any(c => c.ArgLine.Contains("emulator remove") && c.ArgLine.Contains(name));

    [Fact]
    public async Task Deleting_asks_first_and_runs_nothing_yet()
    {
        var (vm, process, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");

            await vm.RemoveCommand.ExecuteAsync(null);

            Assert.True(vm.IsConfirmingDelete);
            Assert.False(Removed(process, "medium_phone"));
        }
    }

    [Fact]
    public async Task The_prompt_says_what_is_about_to_go_and_how_big_it_is()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            var directory = home.Add("medium_phone");
            await Select(vm, "medium_phone");

            await vm.RemoveCommand.ExecuteAsync(null);

            Assert.Contains(directory, vm.DeleteDetail);
            // The config.ini is a few hundred bytes, so a size of some kind must have been measured.
            Assert.Matches(@"\(\d+(\.\d+)? (bytes|KB|MB|GB)\)$", vm.DeleteDetail);
        }
    }

    [Fact]
    public async Task Cancelling_deletes_nothing()
    {
        var (vm, process, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");

            await vm.RemoveCommand.ExecuteAsync(null);
            vm.CancelDeleteCommand.Execute(null);
            await vm.ConfirmDeleteCommand.ExecuteAsync(null);

            Assert.False(vm.IsConfirmingDelete);
            Assert.False(Removed(process, "medium_phone"));
        }
    }

    [Fact]
    public async Task Confirming_deletes_it()
    {
        var (vm, process, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");

            await vm.RemoveCommand.ExecuteAsync(null);
            await vm.ConfirmDeleteCommand.ExecuteAsync(null);

            Assert.True(Removed(process, "medium_phone"));
            Assert.False(vm.IsConfirmingDelete);
        }
    }

    [Fact]
    public async Task Changing_row_mid_prompt_closes_it_and_deletes_nothing()
    {
        // The hazard the pending name exists for: open the prompt on one device, click onto another, then
        // press the button that is still on screen. Re-reading Selected would delete the wrong device.
        var (vm, process, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            home.Add("small_phone");
            await Select(vm, "medium_phone");

            await vm.RemoveCommand.ExecuteAsync(null);
            vm.Selected = vm.Avds.First(a => a.Name == "small_phone");
            await vm.ConfirmDeleteCommand.ExecuteAsync(null);

            Assert.False(vm.IsConfirmingDelete);
            Assert.False(Removed(process, "small_phone"));
            Assert.False(Removed(process, "medium_phone"));
        }
    }

    [Fact]
    public async Task Confirming_twice_only_deletes_once()
    {
        var (vm, process, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");

            await vm.RemoveCommand.ExecuteAsync(null);
            await vm.ConfirmDeleteCommand.ExecuteAsync(null);
            await vm.ConfirmDeleteCommand.ExecuteAsync(null);

            Assert.Single(process.Calls.Where(c => c.ArgLine.Contains("emulator remove")));
        }
    }

    // --- Create ---

    [Fact]
    public async Task Opening_the_create_form_offers_the_installed_images_and_the_devices()
    {
        using var sdk = new TempSdk();
        var (vm, _, home, store) = Build(sdk.Root);
        using (home)
        using (store)
        {
            await vm.BeginCreateCommand.ExecuteAsync(null);

            Assert.True(vm.HasImages);
            Assert.NotEmpty(vm.Images);
            Assert.NotNull(vm.SelectedImage);
            Assert.NotNull(vm.SelectedDevice);
            Assert.NotEmpty(vm.Devices);
        }
    }

    [Fact]
    public async Task Creating_writes_the_avd_and_selects_it()
    {
        using var sdk = new TempSdk();
        var (vm, _, home, store) = Build(sdk.Root);
        using (home)
        using (store)
        {
            await vm.BeginCreateCommand.ExecuteAsync(null);
            vm.NewName = "pixel_api36";
            await vm.CreateCommand.ExecuteAsync(null);

            Assert.NotNull(home.Store.Load("pixel_api36"));
            Assert.Contains(vm.Avds, a => a.Name == "pixel_api36");
            Assert.Equal("pixel_api36", vm.Selected?.Name);
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public async Task An_invalid_name_fails_without_writing_anything()
    {
        using var sdk = new TempSdk();
        var (vm, _, home, store) = Build(sdk.Root);
        using (home)
        using (store)
        {
            await vm.BeginCreateCommand.ExecuteAsync(null);
            vm.NewName = "no spaces";
            await vm.CreateCommand.ExecuteAsync(null);

            Assert.True(vm.MessageIsError);
            Assert.Empty(home.Store.List());
        }
    }

    [Fact]
    public async Task With_no_installed_images_the_form_says_so()
    {
        // No SDK root → no images → creation can't proceed, and the form flags it rather than offering a
        // dead button.
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            await vm.BeginCreateCommand.ExecuteAsync(null);

            Assert.False(vm.HasImages);
            Assert.Empty(vm.Images);
        }
    }

    // --- Project tags (M5) ---

    [Fact]
    public async Task An_avd_that_belongs_to_a_known_project_is_tagged_with_it()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            // A device whose name matches what project "acme-web" expects for its "pixel_7_api34" entry.
            home.Add("acme-web_pixel_7_api34");
            home.Add("scratch_phone");

            // Register a project on disk that claims it.
            var projectPath = Path.Combine(store.Root, "acme-web.emuwren.json");
            var project = Core.Projects.Project.Empty("acme-web").WithEmulator(
                new Core.Projects.ProjectEmulator("pixel_7_api34", "Pixel 7", "medium_phone",
                    "system-images/android-34/google_apis/x86_64", "34", "x86_64", false,
                    new AvdHardware(2048, 256, 4, 1080, 2400, 420, "auto", false),
                    ["system-images/android-34/google_apis/x86_64", "platforms/android-34"]));
            Core.Projects.ProjectStore.Write(projectPath, project);
            // Persist the known-project path via the same store the view-model reads from.
            new Core.Settings.FileSettingsStore(new Core.Store.EmuwrenPaths(store.Root))
                .Save(new Core.Settings.EmuwrenSettings { KnownProjects = [projectPath] });

            await Select(vm, "acme-web_pixel_7_api34");

            var tagged = vm.Avds.First(a => a.Name == "acme-web_pixel_7_api34");
            Assert.True(tagged.HasProject);
            Assert.Equal("acme-web", tagged.ProjectLabel);

            var untagged = vm.Avds.First(a => a.Name == "scratch_phone");
            Assert.False(untagged.HasProject);
        }
    }

    // --- Advanced config.ini editor ---

    [Fact]
    public async Task The_config_editor_loads_every_key_and_saves_edits_surgically()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");

            Assert.NotEmpty(vm.ConfigKeys);

            // Change an existing value, and add a brand-new key.
            var ram = vm.ConfigKeys.First(e => e.Name == "hw.ramSize");
            ram.Value = "4096";
            vm.AddConfigKeyCommand.Execute(null);
            var added = vm.ConfigKeys.Last();
            added.Name = "custom.flag";
            added.Value = "on";

            await vm.SaveConfigCommand.ExecuteAsync(null);

            var config = IniFile.Parse(File.ReadAllText(home.ConfigPath("medium_phone")));
            Assert.Equal("4096", config.Get("hw.ramSize"));
            Assert.Equal("on", config.Get("custom.flag"));
            // An untouched key is still there.
            Assert.Equal("Medium Phone", config.Get("avd.ini.displayname"));
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public async Task Commenting_a_config_row_out_keeps_it_in_the_list_and_comments_it_on_save()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");

            var gpu = vm.ConfigKeys.First(e => e.Name == "hw.gpu.mode");
            var value = gpu.Value;

            vm.ToggleCommentCommand.Execute(gpu);

            // The row stays visible and flagged — it isn't removed from the editor.
            Assert.True(gpu.IsCommented);
            Assert.Contains(vm.ConfigKeys, e => e.Name == "hw.gpu.mode");

            await vm.SaveConfigCommand.ExecuteAsync(null);

            var text = File.ReadAllText(home.ConfigPath("medium_phone"));
            var config = IniFile.Parse(text);

            Assert.Null(config.Get("hw.gpu.mode"));              // no longer live…
            Assert.Contains($"#hw.gpu.mode={value}", text);      // …kept, commented, with its value
        }
    }

    [Fact]
    public async Task Config_keys_are_listed_alphabetically_with_commented_ones_interleaved()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            // Live and commented keys, out of alphabetical order in the file.
            home.Add("medium_phone",
                config: "hw.ramSize=2048\n#hw.gpu.mode=auto\nhw.keyboard=yes\n#abi.type=x86_64\n");
            await Select(vm, "medium_phone");

            var names = vm.ConfigKeys.Select(e => e.Name).ToList();

            Assert.Equal(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), names);
            // A commented key sits in its alphabetical place, not shunted to the end.
            Assert.True(names.IndexOf("abi.type") < names.IndexOf("hw.keyboard"));
        }
    }

    [Fact]
    public async Task Searching_the_advanced_keys_filters_the_visible_list()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");

            var total = vm.ConfigKeys.Count;
            Assert.Equal(total, vm.VisibleConfigKeys.Count); // everything shown to begin with

            vm.ConfigSearch = "gpu";

            Assert.NotEmpty(vm.VisibleConfigKeys);
            Assert.True(vm.VisibleConfigKeys.Count < total);
            Assert.All(vm.VisibleConfigKeys, e => Assert.Contains("gpu", e.Name));
            Assert.Contains(vm.VisibleConfigKeys, e => e.Name == "hw.gpu.mode");

            vm.ConfigSearch = ""; // clearing brings them all back
            Assert.Equal(total, vm.VisibleConfigKeys.Count);
        }
    }

    [Fact]
    public async Task A_newly_added_key_shows_even_under_an_active_search()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            home.Add("medium_phone");
            await Select(vm, "medium_phone");
            vm.ConfigSearch = "gpu";

            vm.AddConfigKeyCommand.Execute(null);

            // The blank new row is visible despite the search, so it can actually be typed into.
            Assert.Contains(vm.VisibleConfigKeys, e => e.Name.Length == 0);
        }
    }

    [Fact]
    public async Task A_commented_key_loads_flagged_and_can_be_uncommented()
    {
        var (vm, _, home, store) = Build();
        using (home)
        using (store)
        {
            // An AVD whose config already has a commented-out setting.
            home.Add("medium_phone",
                config: TempAvdHome.RealConfig + Environment.NewLine + "#custom.flag=on");
            await Select(vm, "medium_phone");

            var flag = vm.ConfigKeys.First(e => e.Name == "custom.flag");
            Assert.True(flag.IsCommented); // loaded already commented

            vm.ToggleCommentCommand.Execute(flag); // bring it back live
            await vm.SaveConfigCommand.ExecuteAsync(null);

            var text = File.ReadAllText(home.ConfigPath("medium_phone"));
            Assert.Equal("on", IniFile.Parse(text).Get("custom.flag")); // now a live key
            Assert.DoesNotContain("#custom.flag", text);                 // the commented line is gone
        }
    }
}
