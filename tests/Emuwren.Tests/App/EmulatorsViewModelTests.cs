using Emuwren.App;
using Emuwren.App.ViewModels;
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

    static (EmulatorsViewModel Vm, RecordingProcessRunner Process, TempAvdHome Home, TempStore Store) Build()
    {
        var home = new TempAvdHome();
        var store = new TempStore();
        var process = new RecordingProcessRunner();

        var services = new AppServices(
            store.Root,
            process,
            // The CLI has to be findable, or every command fails as "not installed" before it does
            // anything the test is actually about.
            new FakeEnvironmentEditor().WithPath(ToolsDir),
            new FakeFileProbe().WithFile(CliExe),
            avdRoot: home.Root);

        return (new EmulatorsViewModel(services, new Navigator()), process, home, store);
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
}
