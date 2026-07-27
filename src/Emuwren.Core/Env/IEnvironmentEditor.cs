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
/// <b>Writes are user scope only</b>, deliberately: setting <c>ANDROID_HOME</c> and extending the user
/// <c>PATH</c> never needs elevation, so Emuwren never asks for it. <b>Reads span both scopes</b>, because
/// they have to — an Android Studio installer commonly sets <c>ANDROID_HOME</c> machine-wide, and a tool
/// that only looked at <c>HKCU</c> would report "not set" while every other program on the machine sees it
/// perfectly well.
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

    /// <summary>Set (or, with a null/empty value, delete) a user variable.</summary>
    void SetUserVariable(string name, string? value);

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
