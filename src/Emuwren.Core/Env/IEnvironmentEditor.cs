using Emuwren.Core.Processes;

namespace Emuwren.Core.Env;

/// <summary>Which scope a variable (or a <c>PATH</c> entry) actually came from.</summary>
public enum VariableScope
{
    /// <summary>Not set anywhere.</summary>
    NotSet,

    /// <summary>Set for this user (<c>HKCU\Environment</c>) — the only scope Emuwren writes.</summary>
    User,

    /// <summary>Set for the whole machine (<c>HKLM</c>), typically by an installer. Read-only to Emuwren.</summary>
    Machine,
}

/// <summary>
/// Reads and writes environment variables.
///
/// <b>Reads span both scopes</b>, because they have to — an Android Studio installer commonly sets
/// <c>ANDROID_HOME</c> machine-wide, and a tool that only looked at <c>HKCU</c> would report "not set" while
/// every other program on the machine sees it perfectly well.
///
/// <b>User-scope writes never need elevation</b>, so they're the default and go through silently.
/// <b>Machine-scope writes always do</b> — <see cref="SetMachineVariable"/> raises a UAC prompt, and can be
/// declined. Nothing calls it unless the user explicitly asked for "everyone".
///
/// The <c>PATH</c> methods work on the <b>raw</b>, unexpanded value. That distinction is a large part of
/// why this interface exists — see <see cref="ReadRawUserPath"/>.
/// </summary>
public interface IEnvironmentEditor
{
    /// <summary>A user variable's value, or null if unset at that scope.</summary>
    string? GetUserVariable(string name);

    /// <summary>A machine variable's value, or null if unset at that scope. Read-only.</summary>
    string? GetMachineVariable(string name);

    /// <summary>
    /// The value a newly-launched process would actually see: user scope shadowing machine scope. This is
    /// what "is it set?" means to the user, so it's what the status checks read.
    /// </summary>
    string? GetEffectiveVariable(string name)
        => GetUserVariable(name) ?? GetMachineVariable(name);

    /// <summary>Set (or, with a null/empty value, delete) a user variable. No elevation needed.</summary>
    void SetUserVariable(string name, string? value);

    /// <summary>
    /// Set (or, with a null/empty value, delete) a <b>machine-wide</b> variable, raising a UAC prompt.
    /// </summary>
    /// <remarks>
    /// Verified by reading the value back afterwards, not by trusting an exit code: an elevated call runs
    /// through ShellExecute, which can't capture output, so reading state back is the only evidence
    /// available. A declined prompt comes back as <see cref="ElevationOutcome.Declined"/> rather than an
    /// error — the user is allowed to change their mind at the prompt.
    /// </remarks>
    ElevationResult SetMachineVariable(string name, string? value);

    /// <summary>
    /// The user <c>PATH</c> exactly as stored, with <c>%VARS%</c> left <b>unexpanded</b>.
    ///
    /// This must never be read via <c>Environment.GetEnvironmentVariable("Path", User)</c>, which expands
    /// them: reading that way and writing the result back would replace every other application's
    /// <c>%SOMETHING%</c> entry with a literal path, silently breaking their environment the next time
    /// the variable they depended on moved. Returns null if the value can't be read, which callers must
    /// treat as "do not write" rather than "empty".
    /// </summary>
    string? ReadRawUserPath();

    /// <summary>
    /// The machine <c>PATH</c> as stored, unexpanded. Read-only — but it must be read, or Emuwren would
    /// offer to add an entry the machine <c>PATH</c> already provides.
    /// </summary>
    string? ReadRawMachinePath();

    /// <summary>
    /// Overwrite the user <c>PATH</c> with a raw value, keeping it expandable so <c>%VARS%</c> inside it
    /// stay live, and notifying the system so newly-launched processes see the change.
    /// </summary>
    void WriteRawUserPath(string value);
}
