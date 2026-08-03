namespace Emuwren.Core.Teardown;

/// <summary>
/// One reversible piece of setup.
///
/// <b>Every one of these is destructive and outside this repo's control</b> — see the teardown section of
/// CLAUDE.md. Nothing here may be driven from a test, a script, or a headless entry point.
/// </summary>
public enum TeardownAction
{
    /// <summary>
    /// Stop the adb server. Not destructive in itself, but a prerequisite for the deletes: adb runs out of
    /// <c>platform-tools</c> and holds the SDK open.
    /// </summary>
    StopAdbServer,

    /// <summary>
    /// Force-stop any running emulator. Not destructive to what setup created — the AVD survives — but a
    /// prerequisite for deleting the AVDs or the SDK: a live emulator holds its disk images and the SDK's own
    /// emulator binaries open, so a delete fails on locked files while it's up.
    /// </summary>
    StopEmulators,

    /// <summary>Delete the user-scope <c>ANDROID_HOME</c>.</summary>
    ClearAndroidHome,

    /// <summary>Delete the machine-wide <c>ANDROID_HOME</c>. Raises a UAC prompt.</summary>
    ClearMachineAndroidHome,

    /// <summary>Delete the user-scope <c>ANDROID_SDK_ROOT</c> (the deprecated variable).</summary>
    ClearLegacySdkRoot,

    /// <summary>Remove the <c>platform-tools</c> entry from the user <c>PATH</c>.</summary>
    RemovePathEntry,

    /// <summary>Uninstall the Android CLI through winget.</summary>
    UninstallCli,

    /// <summary>Delete the CLI's own data directory — its bundled JRE, jar, and first-run state.</summary>
    DeleteCliData,

    /// <summary>Delete every AVD, including its disk images and user data.</summary>
    DeleteAllAvds,

    /// <summary>
    /// Delete the SDK itself — <c>%LOCALAPPDATA%\Android</c> and, if it lives elsewhere, the resolved SDK
    /// root. Typically the largest thing on this page by orders of magnitude.
    /// </summary>
    DeleteSdkDirectory,
}

/// <summary>
/// A teardown action as it applies to <i>this</i> machine right now: what it would do, what it would
/// destroy, and whether there's anything to do at all.
/// </summary>
/// <param name="Action">Which action.</param>
/// <param name="Title">Short label.</param>
/// <param name="Detail">What is actually there to be removed — a concrete path or value, never a generic
/// description, because this is the last thing the user reads before agreeing to destroy it.</param>
/// <param name="Available">There is something to do. False means already gone, or blocked.</param>
/// <param name="Blocker">Why it can't run, when <see cref="Available"/> is false and it isn't simply done.</param>
/// <param name="Irreversible">Destroys data that no amount of re-running setup brings back — emulator
/// disk images, chiefly. Drives a stronger warning in the UI.</param>
public sealed record TeardownItem(
    TeardownAction Action,
    string Title,
    string Detail,
    bool Available,
    string? Blocker = null,
    bool Irreversible = false)
{
    /// <summary>Nothing to do because it's already in the torn-down state.</summary>
    public bool AlreadyDone => !Available && Blocker is null;
}

/// <summary>What one action did.</summary>
/// <param name="Action">Which action.</param>
/// <param name="Succeeded">It did what it said.</param>
/// <param name="Message">A user-facing sentence — including what could <i>not</i> be undone.</param>
public sealed record TeardownOutcome(TeardownAction Action, bool Succeeded, string Message);
