using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Processes;
using Emuwren.Core.Sdk;

namespace Emuwren.Tests.Sdk;

/// <summary>
/// The pre-flight that stops the Android CLI being asked to replace a package it can't delete. Without it
/// the CLI throws <c>java.nio.file.AccessDeniedException</c> out of <c>Files.delete</c> and writes a crash
/// report — which is what "update platform-tools while adb is running" did on the development machine.
/// </summary>
public class SdkPackageLocksTests
{
    const string Sdk = @"C:\sdk";
    static readonly string Adb = Path.Combine(Sdk, "platform-tools", "adb.exe");
    static readonly string Emulator = Path.Combine(Sdk, "emulator", "emulator.exe");

    static SdkPackageLocks Build(
        FakeProcessInspector? processes = null,
        string? sdkRoot = Sdk,
        Func<string?>? cliSdkPath = null)
    {
        var probe = new FakeFileProbe().WithFile(Adb);
        var editor = new FakeEnvironmentEditor().WithPath("");
        if (sdkRoot is { Length: > 0 }) editor.WithVariable(EnvironmentService.AndroidHomeVar, sdkRoot);

        var tools = new SdkTools(new EnvironmentService(editor, probe), probe);
        var guard = new AdbServerGuard(new RecordingProcessRunner(), tools, processes ?? new FakeProcessInspector());
        return new SdkPackageLocks(guard, tools, cliSdkPath);
    }

    // --- Where a package lives ---

    [Theory]
    [InlineData("platform-tools", @"C:\sdk\platform-tools")]
    [InlineData("emulator", @"C:\sdk\emulator")]
    [InlineData("build-tools/35.0.0", @"C:\sdk\build-tools\35.0.0")]
    [InlineData("system-images/android-36/google_apis/x86_64", @"C:\sdk\system-images\android-36\google_apis\x86_64")]
    public void A_package_id_is_its_directory_under_the_sdk(string path, string expected)
        => Assert.Equal(expected, Build().DirectoryOf(path));

    [Fact]
    public void With_no_sdk_root_and_nobody_to_ask_there_is_nothing_to_check()
    {
        // Not an error here — Home reports an unset ANDROID_HOME, and inventing a path would be worse.
        var locks = Build(sdkRoot: null);

        Assert.Null(locks.Root);
        Assert.Null(locks.DirectoryOf("platform-tools"));
        Assert.Empty(locks.HoldersOf("platform-tools"));
        Assert.Null(locks.Blocker("platform-tools"));
    }

    [Fact]
    public void With_android_home_unset_the_cli_is_asked_where_the_sdk_is()
    {
        // The state the crash was reported from: ANDROID_HOME unset, CLI happily using its own default.
        // Without this fallback the guard is a no-op on exactly the machines that need it.
        var locks = Build(
            new FakeProcessInspector().With(48512, "adb", Adb),
            sdkRoot: null,
            cliSdkPath: () => Sdk);

        Assert.Equal(Sdk, locks.Root);
        Assert.Contains("adb (48512)", locks.Blocker("platform-tools"));
    }

    [Fact]
    public void A_configured_root_beats_the_clis_answer_and_is_not_asked_for()
    {
        var asked = 0;
        var locks = Build(sdkRoot: Sdk, cliSdkPath: () => { asked++; return @"D:\somewhere-else"; });

        Assert.Equal(Sdk, locks.Root);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void The_cli_is_asked_once_and_the_answer_remembered()
    {
        // Every package in a batch calls through here, and the fallback costs an "android info".
        var asked = 0;
        var locks = Build(sdkRoot: null, cliSdkPath: () => { asked++; return Sdk; });

        locks.Blocker("platform-tools");
        locks.Blocker("emulator");
        locks.BlockerForWholeSdk();

        Assert.Equal(1, asked);
    }

    [Fact]
    public void A_cli_that_throws_leaves_the_check_disabled_rather_than_failing_the_install()
    {
        // Best-effort: not knowing where the SDK is must never be the reason an install doesn't run.
        var locks = Build(sdkRoot: null, cliSdkPath: () => throw new InvalidOperationException("no CLI"));

        Assert.Null(locks.Root);
        Assert.Null(locks.Blocker("platform-tools"));
    }

    // --- What blocks what ---

    [Fact]
    public void A_running_adb_blocks_platform_tools()
    {
        var locks = Build(new FakeProcessInspector().With(48512, "adb", Adb));

        var blocker = locks.Blocker("platform-tools");

        Assert.NotNull(blocker);
        Assert.Contains("adb (48512)", blocker);
        // The remedy matters more than the diagnosis — the CLI's own crash already says "access denied".
        Assert.Contains("Stop the adb server", blocker);
    }

    [Fact]
    public void A_running_adb_does_not_block_an_unrelated_package()
    {
        // The check is per-package, so a locked platform-tools mustn't stop a system image installing.
        var locks = Build(new FakeProcessInspector().With(48512, "adb", Adb));

        Assert.Null(locks.Blocker("system-images/android-36/google_apis/x86_64"));
        Assert.Null(locks.Blocker("build-tools/35.0.0"));
    }

    [Fact]
    public void A_running_emulator_blocks_the_emulator_package()
    {
        var locks = Build(new FakeProcessInspector().With(9001, "emulator", Emulator));

        var blocker = locks.Blocker("emulator");

        Assert.NotNull(blocker);
        Assert.Contains("emulator (9001)", blocker);
        // Not adb, so pointing at the adb server would be wrong advice.
        Assert.DoesNotContain("Stop the adb server", blocker);
        Assert.Contains("Close it", blocker);
    }

    [Fact]
    public void Nothing_running_blocks_nothing()
        => Assert.Null(Build().Blocker("platform-tools"));

    [Fact]
    public void A_process_elsewhere_on_the_machine_is_not_a_holder()
    {
        // UnderAnyOf matches by where the image lives; an adb from a different SDK isn't holding this one.
        var elsewhere = new FakeProcessInspector().With(1, "adb", @"D:\other-sdk\platform-tools\adb.exe");

        Assert.Null(Build(elsewhere).Blocker("platform-tools"));
    }

    // --- Updating everything ---

    [Fact]
    public void Updating_the_whole_sdk_is_blocked_by_anything_inside_it()
    {
        // "sdk update" with no package rewrites platform-tools among others, so the target is the SDK root.
        var locks = Build(new FakeProcessInspector().With(48512, "adb", Adb));

        var blocker = locks.BlockerForWholeSdk();

        Assert.NotNull(blocker);
        Assert.Contains("adb (48512)", blocker);
    }

    [Fact]
    public void Updating_the_whole_sdk_is_fine_when_nothing_is_running()
        => Assert.Null(Build().BlockerForWholeSdk());

    [Fact]
    public void Several_holders_are_all_named()
    {
        var locks = Build(new FakeProcessInspector()
            .With(48512, "adb", Adb)
            .With(9001, "emulator", Emulator));

        var blocker = locks.BlockerForWholeSdk();

        Assert.NotNull(blocker);
        Assert.Contains("adb (48512)", blocker);
        Assert.Contains("emulator (9001)", blocker);
        Assert.Contains("are running", blocker);
    }
}
