using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Processes;

namespace Emuwren.Tests.Emulator;

public class AdbServerGuardTests
{
    const string Sdk = @"C:\sdk";
    static readonly string Adb = Path.Combine(Sdk, "platform-tools", "adb.exe");

    static (AdbServerGuard Guard, RecordingProcessRunner Process, FakeProcessInspector Processes) Build(
        bool adbInstalled = true, FakeProcessInspector? processes = null)
    {
        var probe = new FakeFileProbe().WithDirectory(Path.Combine(Sdk, "platform-tools"));
        if (adbInstalled) probe.WithFile(Adb);

        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var tools = new SdkTools(new EnvironmentService(editor, probe), probe);

        var inspector = processes ?? new FakeProcessInspector();
        var runner = new RecordingProcessRunner();
        return (new AdbServerGuard(runner, tools, inspector), runner, inspector);
    }

    static FakeProcessInspector ServerUp(int id = 48512)
        => new FakeProcessInspector().With(id, "adb", Adb);

    // --- Status ---

    [Fact]
    public void Reports_the_server_as_stopped_when_no_adb_is_running()
    {
        var (guard, _, _) = Build();

        Assert.False(guard.Status().Running);
    }

    [Fact]
    public void Checking_status_never_runs_adb()
    {
        // The whole point. `adb devices`, `adb start-server` — nearly every adb command starts the server,
        // so asking adb whether it's running would start the thing we're checking for.
        var (guard, process, _) = Build(processes: ServerUp());

        guard.Status();

        Assert.Empty(process.Calls);
    }

    [Fact]
    public void Reports_the_running_server_with_its_pid_and_path()
    {
        var (guard, _, _) = Build(processes: ServerUp(48512));

        var status = guard.Status();

        Assert.True(status.Running);
        Assert.Equal("adb (48512)", status.Describe);
        Assert.Equal([Adb], status.Paths);
    }

    [Fact]
    public void Reports_two_servers_when_a_second_sdks_adb_has_taken_the_port()
    {
        var processes = new FakeProcessInspector()
            .With(1, "adb", Adb)
            .With(2, "adb", @"D:\other-sdk\platform-tools\adb.exe");
        var (guard, _, _) = Build(processes: processes);

        var status = guard.Status();

        Assert.Equal(2, status.Processes.Count);
        Assert.Equal(2, status.Paths.Count);
    }

    [Fact]
    public void An_unrelated_process_is_not_mistaken_for_the_server()
    {
        var (guard, _, _) = Build(processes: new FakeProcessInspector().With(9, "notepad", @"C:\notepad.exe"));

        Assert.False(guard.Status().Running);
    }

    // --- Stopping ---

    [Fact]
    public void Stopping_a_server_that_isnt_running_does_nothing_at_all()
    {
        var (guard, process, _) = Build();

        var result = guard.Stop();

        Assert.True(result.Stopped);
        Assert.False(result.Forced);
        Assert.Contains("wasn't running", result.Message);
        Assert.Empty(process.Calls);
    }

    [Fact]
    public void Stopping_asks_politely_first()
    {
        var processes = ServerUp();
        var (guard, process, _) = Build(processes: processes);
        // Model kill-server working: adb goes away.
        process.Responds((_, args) =>
        {
            if (!args.Contains("kill-server")) return null;
            processes.Without(48512);
            return new ProcessResult("", [], 0, "", "");
        });

        var result = guard.Stop();

        Assert.True(result.Stopped);
        Assert.False(result.Forced);
        Assert.Equal("kill-server", Assert.Single(process.Calls).ArgLine);
        Assert.Empty(processes.Terminated);
    }

    [Fact]
    public void A_server_that_survives_kill_server_is_terminated()
    {
        // kill-server only asks nicely, and something that keeps restarting adb can leave one running. The
        // caller is about to delete the directory it's running from, so being polite twice isn't useful.
        var processes = ServerUp(777);
        var (guard, _, _) = Build(processes: processes);

        var result = guard.Stop();

        Assert.True(result.Stopped);
        Assert.True(result.Forced);
        Assert.Contains("had to be terminated", result.Message);
        Assert.Equal([777], processes.Terminated);
    }

    [Fact]
    public void A_server_that_cannot_be_killed_is_reported_with_what_to_close()
    {
        var processes = ServerUp(777);
        processes.TerminateFails = true;
        var (guard, _, _) = Build(processes: processes);

        var result = guard.Stop();

        Assert.False(result.Stopped);
        Assert.Contains("adb (777)", result.Message);
        // Names the usual culprit rather than leaving the user to guess.
        Assert.Contains("Android Studio", result.Message);
        Assert.Single(result.Survivors);
    }

    [Fact]
    public void A_missing_adb_goes_straight_to_terminating()
    {
        // Half-deleted SDK: there's no adb left to ask nicely with, but the server is still up.
        var processes = ServerUp(555);
        var (guard, process, _) = Build(adbInstalled: false, processes: processes);

        var result = guard.Stop();

        Assert.True(result.Stopped);
        Assert.True(result.Forced);
        Assert.Empty(process.Calls);
        Assert.Equal([555], processes.Terminated);
    }

    [Fact]
    public void A_failing_kill_server_still_falls_through_to_terminating()
    {
        var processes = ServerUp(321);
        var (guard, process, _) = Build(processes: processes);
        process.Default = new ProcessResult("", [], 1, "", "error: cannot connect");

        var result = guard.Stop();

        Assert.True(result.Stopped);
        Assert.Equal([321], processes.Terminated);
    }

    // --- Holders ---

    [Fact]
    public void Finds_a_process_running_out_of_a_directory_about_to_be_deleted()
    {
        var (guard, _, _) = Build(processes: ServerUp(42));

        var holders = guard.HoldersOf([Sdk]);

        Assert.Equal("adb (42)", Assert.Single(holders).Describe);
    }

    [Fact]
    public void A_process_outside_the_directory_is_not_a_holder()
    {
        var processes = new FakeProcessInspector().With(1, "adb", @"D:\elsewhere\adb.exe");
        var (guard, _, _) = Build(processes: processes);

        Assert.Empty(guard.HoldersOf([Sdk]));
    }

    [Fact]
    public void A_process_whose_path_couldnt_be_read_is_not_guessed_at()
    {
        // MainModule throws for elevated or other-user processes. Better to miss one than to accuse it.
        var processes = new FakeProcessInspector().With(1, "adb", null);
        var (guard, _, _) = Build(processes: processes);

        Assert.Empty(guard.HoldersOf([Sdk]));
    }

    [Fact]
    public void An_emulator_running_from_the_sdk_is_found_too()
    {
        var processes = new FakeProcessInspector()
            .With(10, "qemu-system-x86_64", Path.Combine(Sdk, "emulator", "qemu", "qemu-system-x86_64.exe"));
        var (guard, _, _) = Build(processes: processes);

        Assert.Single(guard.HoldersOf([Sdk]));
    }

    // --- Running emulators ---

    static readonly string EmulatorExe = Path.Combine(Sdk, "emulator", "emulator.exe");
    static readonly string Qemu = Path.Combine(Sdk, "emulator", "qemu", "windows-x86_64", "qemu-system-x86_64.exe");

    /// <summary>The emulator half needs emulator.exe to resolve, so its directory is known.</summary>
    static (AdbServerGuard Guard, RecordingProcessRunner Process, FakeProcessInspector Processes) BuildWithEmulator(
        FakeProcessInspector? processes = null)
    {
        var probe = new FakeFileProbe()
            .WithDirectory(Path.Combine(Sdk, "platform-tools"))
            .WithFile(Adb)
            .WithFile(EmulatorExe);
        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var tools = new SdkTools(new EnvironmentService(editor, probe), probe);

        var inspector = processes ?? new FakeProcessInspector();
        var runner = new RecordingProcessRunner();
        return (new AdbServerGuard(runner, tools, inspector), runner, inspector);
    }

    [Fact]
    public void Reads_running_emulators_from_the_process_list_without_starting_anything()
    {
        // The qemu VM runs from deep under the SDK's emulator folder; it's the process that holds pstore.bin.
        var (guard, process, _) = BuildWithEmulator(new FakeProcessInspector().With(31337, "qemu-system-x86_64", Qemu));

        var running = guard.RunningEmulators();

        Assert.Equal("qemu-system-x86_64 (31337)", Assert.Single(running).Describe);
        // Detecting one must never shell out — asking adb or the emulator would start what we're detecting.
        Assert.Empty(process.Calls);
    }

    [Fact]
    public void Reports_no_running_emulators_when_the_emulator_package_isnt_installed()
    {
        // With no emulator.exe, its directory is unknown, so there's nothing to match against — and a qemu
        // from some other SDK isn't ours to claim.
        var (guard, _, _) = Build(processes: new FakeProcessInspector()
            .With(1, "qemu-system-x86_64", @"D:\other-sdk\emulator\qemu-system-x86_64.exe"));

        Assert.Empty(guard.RunningEmulators());
    }

    [Fact]
    public void Stopping_emulators_when_none_run_does_nothing()
    {
        var (guard, _, processes) = BuildWithEmulator();

        var result = guard.StopEmulators();

        Assert.True(result.Stopped);
        Assert.Contains("No emulator was running", result.Message);
        Assert.Empty(processes.Terminated);
    }

    [Fact]
    public void Stopping_emulators_terminates_every_running_process()
    {
        // Both the launcher and the qemu VM it spawned, each running from the SDK's emulator folder.
        var processes = new FakeProcessInspector()
            .With(100, "emulator", EmulatorExe)
            .With(200, "qemu-system-x86_64", Qemu);
        var (guard, _, _) = BuildWithEmulator(processes);

        var result = guard.StopEmulators();

        Assert.True(result.Stopped);
        Assert.Contains("Stopped 2 running emulators", result.Message);
        Assert.Equal([100, 200], processes.Terminated);
    }

    [Fact]
    public void An_emulator_that_cannot_be_terminated_is_reported_with_what_to_close()
    {
        var processes = new FakeProcessInspector().With(31337, "qemu-system-x86_64", Qemu);
        processes.TerminateFails = true;
        var (guard, _, _) = BuildWithEmulator(processes);

        var result = guard.StopEmulators();

        Assert.False(result.Stopped);
        Assert.Contains("qemu-system-x86_64 (31337)", result.Message);
        Assert.Contains("by hand", result.Message);
        Assert.Single(result.Survivors);
    }
}
