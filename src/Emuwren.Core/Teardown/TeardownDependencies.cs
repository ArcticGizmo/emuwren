namespace Emuwren.Core.Teardown;

/// <summary>
/// Which teardown actions <b>require</b> another to be run first, because the prerequisite stops a process
/// that holds files open inside what the dependent action deletes.
/// </summary>
/// <remarks>
/// Pure data — no paths, no execution, nothing that could reach the destructive surface. The one entry that
/// matters: deleting the SDK needs the adb server stopped, because adb runs out of <c>platform-tools</c>
/// inside the SDK and Windows won't delete a running image or its loaded DLLs. This is not hypothetical — a
/// real teardown removed 7.75 GB but left <c>adb.exe</c> and its two DLLs behind (see the teardown section
/// of CLAUDE.md). The UI uses this to tick and lock the prerequisite the moment the dependent is ticked, so
/// the user can't miss it.
/// </remarks>
public static class TeardownDependencies
{
    static readonly IReadOnlyDictionary<TeardownAction, IReadOnlyList<TeardownAction>> Prerequisites =
        new Dictionary<TeardownAction, IReadOnlyList<TeardownAction>>
        {
            // adb runs out of platform-tools and a live emulator runs out of the SDK's own binaries, so both
            // hold the SDK open. The UI only locks on the ones actually running, so on a machine with just
            // adb up, only "Stop the adb server" is forced.
            [TeardownAction.DeleteSdkDirectory] = [TeardownAction.StopAdbServer, TeardownAction.StopEmulators],
        };

    /// <summary>The actions <paramref name="action"/> requires to have run first. Empty for most actions.</summary>
    public static IReadOnlyList<TeardownAction> PrerequisitesOf(TeardownAction action)
        => Prerequisites.TryGetValue(action, out var reqs) ? reqs : [];

    /// <summary>
    /// The prerequisite actions that must be on because something in <paramref name="selected"/> needs them.
    /// The UI ticks and locks exactly these.
    /// </summary>
    public static IReadOnlySet<TeardownAction> ForcedBy(IEnumerable<TeardownAction> selected)
    {
        var forced = new HashSet<TeardownAction>();
        foreach (var action in selected)
            foreach (var prerequisite in PrerequisitesOf(action))
                forced.Add(prerequisite);
        return forced;
    }
}
