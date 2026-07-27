using Emuwren.Core.Processes;

namespace Emuwren.Core.Env;

/// <summary>Which scope an environment change should be written at.</summary>
public enum WriteScope
{
    /// <summary>This user only (<c>HKCU</c>). No elevation.</summary>
    CurrentUser,

    /// <summary>Every user on the machine (<c>HKLM</c>). Raises a UAC prompt.</summary>
    Everyone,
}

/// <summary>A proposed <c>PATH</c> change, so it can be shown before it's made.</summary>
/// <param name="Before">The raw <c>PATH</c> as stored now.</param>
/// <param name="After">What it would become.</param>
/// <param name="Changes">False when the edit is a no-op (already present / already absent).</param>
public sealed record PathChange(string Before, string After, bool Changes);

/// <summary>
/// Reads and edits the Android bits of the user environment: <c>ANDROID_HOME</c> and the
/// <c>platform-tools</c> entry on the user <c>PATH</c>. Everything here is user scope, so nothing needs
/// elevation.
/// </summary>
public sealed class EnvironmentService(IEnvironmentEditor editor, IFileProbe probe)
{
    /// <summary>The variable every Android tool reads to find the SDK.</summary>
    public const string AndroidHomeVar = "ANDROID_HOME";

    /// <summary>The older name for the same thing. Read for the disagreement warning; never written.</summary>
    public const string LegacySdkRootVar = "ANDROID_SDK_ROOT";

    /// <summary>
    /// The <c>PATH</c> entry Emuwren adds. Deliberately unexpanded, so it keeps following
    /// <c>ANDROID_HOME</c> if the SDK is ever moved — which is the whole reason to prefer a variable over
    /// a literal path.
    /// </summary>
    public const string PlatformToolsEntry = "%" + AndroidHomeVar + "%\\platform-tools";

    /// <summary>
    /// Files and folders that mark a directory as an Android SDK. Any one is enough — a partially
    /// populated SDK (say, only <c>platform-tools</c> installed) is still the right directory.
    /// </summary>
    static readonly string[] SdkMarkers =
        ["platform-tools", "platforms", "cmdline-tools", "build-tools", "licenses", "emulator", "system-images"];

    /// <summary>Take a snapshot of the current state.</summary>
    public EnvironmentReport Read()
    {
        // The effective value, not the user-scope one: an Android Studio installer often sets
        // ANDROID_HOME machine-wide, and reporting that as "not set" would be flatly wrong.
        var home = editor.GetEffectiveVariable(AndroidHomeVar);
        var rawPath = editor.ReadRawUserPath();
        var expanded = ExpandedEntries(home);

        return new EnvironmentReport(
            AndroidHome: home,
            AndroidHomeScope: ScopeOf(AndroidHomeVar),
            AndroidHomeExists: home is { Length: > 0 } && probe.DirectoryExists(home),
            AndroidHomeLooksLikeSdk: home is { Length: > 0 } && LooksLikeSdk(home),
            LegacySdkRoot: editor.GetEffectiveVariable(LegacySdkRootVar),
            PlatformToolsScope: PathEntryScope(rawPath, expanded),
            PathReadable: rawPath is not null,
            RawPath: rawPath);
    }

    /// <summary>Which scope a variable's effective value came from.</summary>
    VariableScope ScopeOf(string name)
    {
        if (editor.GetUserVariable(name) is { Length: > 0 }) return VariableScope.User;
        if (editor.GetMachineVariable(name) is { Length: > 0 }) return VariableScope.Machine;
        return VariableScope.NotSet;
    }

    /// <summary>
    /// Where <c>platform-tools</c> sits on the <c>PATH</c>. The machine <c>PATH</c> is checked too, so a
    /// machine-wide entry isn't mistaken for a missing one and duplicated at user scope.
    /// </summary>
    VariableScope PathEntryScope(string? rawUserPath, string[] expanded)
    {
        if (PathEntries.Contains(rawUserPath, PlatformToolsEntry, expanded)) return VariableScope.User;
        if (PathEntries.Contains(editor.ReadRawMachinePath(), PlatformToolsEntry, expanded))
            return VariableScope.Machine;
        return VariableScope.NotSet;
    }

    /// <summary>Does <paramref name="directory"/> contain anything that marks it as an Android SDK?</summary>
    public bool LooksLikeSdk(string directory)
        => SdkMarkers.Any(marker => probe.DirectoryExists(Path.Combine(directory, marker))
                                 || probe.FileExists(Path.Combine(directory, marker)));

    /// <summary>
    /// Point <c>ANDROID_HOME</c> at <paramref name="path"/> for the current user. No elevation.
    /// </summary>
    /// <param name="allowMissing">Permits a directory that doesn't exist yet. Off by default: setting the
    /// variable to a typo is worse than not setting it, because everything downstream then fails
    /// confusingly rather than saying "not configured".</param>
    /// <exception cref="ArgumentException">The path is blank, or missing and <paramref name="allowMissing"/> is false.</exception>
    public void SetAndroidHome(string path, bool allowMissing = false)
        => editor.SetUserVariable(AndroidHomeVar, Validated(path, allowMissing));

    /// <summary>
    /// Point <c>ANDROID_HOME</c> at <paramref name="path"/> for <b>every user on the machine</b>. Raises a
    /// UAC prompt, which the user may decline.
    /// </summary>
    /// <remarks>
    /// Worth having despite the prompt: a machine-wide value is what an Android Studio install writes, so
    /// it's the scope some setups expect — and once one exists, a user-scope value only shadows it, which is
    /// confusing to debug. Setting it at the same scope keeps the machine's story straight.
    /// </remarks>
    public ElevationResult SetAndroidHomeForEveryone(string path, bool allowMissing = false)
        => editor.SetMachineVariable(AndroidHomeVar, Validated(path, allowMissing));

    /// <summary>Clear the machine-wide <c>ANDROID_HOME</c>. Raises a UAC prompt.</summary>
    public ElevationResult ClearMachineAndroidHome() => editor.SetMachineVariable(AndroidHomeVar, null);

    /// <summary>Trim and sanity-check a proposed SDK path.</summary>
    string Validated(string path, bool allowMissing)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Give a path to the Android SDK.");

        var trimmed = path.Trim().TrimEnd('\\', '/');
        if (!allowMissing && !probe.DirectoryExists(trimmed))
            throw new ArgumentException($"“{trimmed}” doesn't exist.");

        return trimmed;
    }

    /// <summary>What adding the <c>platform-tools</c> entry would do, without doing it.</summary>
    public PathChange PreviewAddPlatformTools() => Preview(add: true);

    /// <summary>What removing the <c>platform-tools</c> entry would do, without doing it.</summary>
    public PathChange PreviewRemovePlatformTools() => Preview(add: false);

    /// <summary>
    /// Add <c>%ANDROID_HOME%\platform-tools</c> to the user <c>PATH</c>. A no-op when it's already there
    /// in any spelling.
    /// </summary>
    /// <returns>The change that was applied.</returns>
    public PathChange AddPlatformToolsToPath() => Apply(Preview(add: true));

    /// <summary>
    /// Remove the <c>platform-tools</c> entry from the <b>user</b> <c>PATH</c>, in every spelling. A
    /// machine-wide entry is left alone — removing it would need elevation, which Emuwren never asks for.
    /// </summary>
    public PathChange RemovePlatformToolsFromPath() => Apply(Preview(add: false));

    PathChange Preview(bool add)
    {
        // A failed read must never become a write: treating "couldn't read" as "empty" would replace the
        // user's entire PATH with a single entry.
        if (editor.ReadRawUserPath() is not { } before)
            throw new InvalidOperationException(
                "Couldn't read your PATH from the registry, so Emuwren won't change it.");

        var expanded = ExpandedEntries(editor.GetEffectiveVariable(AndroidHomeVar));
        var after = add
            ? PathEntries.Add(before, PlatformToolsEntry, expanded)
            : PathEntries.Remove(before, PlatformToolsEntry, expanded);

        return new PathChange(before, after, !string.Equals(before, after, StringComparison.Ordinal));
    }

    PathChange Apply(PathChange change)
    {
        if (change.Changes) editor.WriteRawUserPath(change.After);
        return change;
    }

    /// <summary>
    /// The already-expanded spellings of the entry, so an SDK path written out in full still counts as
    /// present. Without this, a machine whose PATH literally contains
    /// <c>C:\Users\you\AppData\Local\Android\Sdk\platform-tools</c> would be offered a duplicate.
    /// </summary>
    static string[] ExpandedEntries(string? androidHome)
        => androidHome is { Length: > 0 }
            ? [Path.Combine(androidHome.TrimEnd('\\', '/'), "platform-tools")]
            : [];
}
