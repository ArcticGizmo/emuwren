namespace Emuwren.Core.Env;

/// <summary>
/// The state of the Android-related parts of the user's environment, as one snapshot. Home renders this
/// directly, so every field is a question a user might ask rather than a raw value.
///
/// Values are the <b>effective</b> ones — what a newly-launched process would see, with user scope
/// shadowing machine scope — and each carries the scope it came from. That matters because Emuwren only
/// ever writes user scope: when something is already set machine-wide, the honest thing to say is "it's
/// set, by an installer, and Emuwren won't touch it" rather than either "not set" or "I'll fix that".
/// </summary>
/// <param name="AndroidHome">The effective <c>ANDROID_HOME</c>, or null if set nowhere.</param>
/// <param name="AndroidHomeScope">Which scope that value came from.</param>
/// <param name="AndroidHomeExists">The directory it names is actually there.</param>
/// <param name="AndroidHomeLooksLikeSdk">It contains the things an SDK contains — so it isn't just an
/// existing but wrong folder.</param>
/// <param name="LegacySdkRoot">The deprecated <c>ANDROID_SDK_ROOT</c>, effective value, or null.</param>
/// <param name="PlatformToolsScope">Where <c>platform-tools</c> is on the <c>PATH</c>, if anywhere — in
/// either its unexpanded or expanded spelling.</param>
/// <param name="PathReadable">The raw user <c>PATH</c> could be read. When false, Emuwren must refuse to
/// write it — see <see cref="IEnvironmentEditor.ReadRawUserPath"/>.</param>
/// <param name="RawPath">The raw user <c>PATH</c>, for the change preview.</param>
public sealed record EnvironmentReport(
    string? AndroidHome,
    VariableScope AndroidHomeScope,
    bool AndroidHomeExists,
    bool AndroidHomeLooksLikeSdk,
    string? LegacySdkRoot,
    VariableScope PlatformToolsScope,
    bool PathReadable,
    string? RawPath)
{
    /// <summary><c>ANDROID_HOME</c> is set somewhere, present, and plausibly an SDK.</summary>
    public bool AndroidHomeUsable =>
        AndroidHome is { Length: > 0 } && AndroidHomeExists && AndroidHomeLooksLikeSdk;

    /// <summary>
    /// <c>ANDROID_HOME</c> comes from a machine-wide setting, so changing it here would mean adding a
    /// user-scope value that shadows it rather than editing the original.
    /// </summary>
    public bool AndroidHomeIsMachineWide => AndroidHomeScope == VariableScope.Machine;

    /// <summary><c>platform-tools</c> is reachable from the <c>PATH</c> at some scope.</summary>
    public bool PlatformToolsOnPath => PlatformToolsScope != VariableScope.NotSet;

    /// <summary>
    /// The <c>PATH</c> entry comes from the machine <c>PATH</c>. Adding a user-scope copy would be a
    /// harmless duplicate, so Emuwren doesn't offer to — and can't remove the machine one without
    /// elevation it never asks for.
    /// </summary>
    public bool PlatformToolsIsMachineWide => PlatformToolsScope == VariableScope.Machine;

    /// <summary>
    /// The legacy variable is set and points somewhere else. Tools disagree about which of the two wins,
    /// so a mismatch is a real trap and worth warning about — but it isn't an error, and Emuwren doesn't
    /// touch <c>ANDROID_SDK_ROOT</c> uninvited.
    /// </summary>
    public bool LegacyDisagrees =>
        LegacySdkRoot is { Length: > 0 } legacy &&
        AndroidHome is { Length: > 0 } home &&
        !string.Equals(legacy.TrimEnd('\\', '/'), home.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>A phrase for the UI, e.g. "set for this user".</summary>
    public string AndroidHomeScopeLabel => AndroidHomeScope switch
    {
        VariableScope.User => "set for your user",
        VariableScope.Machine => "set for the whole machine",
        _ => "not set",
    };
}
