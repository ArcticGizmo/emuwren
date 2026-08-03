using Emuwren.Core.Teardown;

namespace Emuwren.Tests.Teardown;

/// <summary>
/// Pure map only — no paths, no service, no execution, so it stays well clear of the teardown surface the
/// CLAUDE.md rule fences off.
/// </summary>
public class TeardownDependenciesTests
{
    [Fact]
    public void Deleting_the_sdk_requires_stopping_the_adb_server()
    {
        Assert.Contains(TeardownAction.StopAdbServer,
            TeardownDependencies.PrerequisitesOf(TeardownAction.DeleteSdkDirectory));
    }

    [Fact]
    public void Selecting_the_sdk_delete_forces_stopping_adb_and_any_emulator()
    {
        // Both can hold the SDK open. Which of them is actually ticked-and-locked is decided in the view
        // model by whether the process is running; the map just names the candidates.
        var forced = TeardownDependencies.ForcedBy([TeardownAction.DeleteSdkDirectory]);

        Assert.Contains(TeardownAction.StopAdbServer, forced);
        Assert.Contains(TeardownAction.StopEmulators, forced);
    }

    [Fact]
    public void An_action_with_no_prerequisites_forces_nothing()
    {
        Assert.Empty(TeardownDependencies.PrerequisitesOf(TeardownAction.ClearAndroidHome));
        Assert.Empty(TeardownDependencies.ForcedBy([TeardownAction.ClearAndroidHome]));
    }

    [Fact]
    public void Nothing_selected_forces_nothing()
    {
        Assert.Empty(TeardownDependencies.ForcedBy([]));
    }
}
