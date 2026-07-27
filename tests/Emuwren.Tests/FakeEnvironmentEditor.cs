using Emuwren.Core.Env;

namespace Emuwren.Tests;

/// <summary>
/// An in-memory <see cref="IEnvironmentEditor"/>. Every environment test uses this — the real editor
/// writes to <c>HKCU\Environment</c>, and a test suite has no business touching the developer's PATH.
/// </summary>
public sealed class FakeEnvironmentEditor : IEnvironmentEditor
{
    readonly Dictionary<string, string> _user = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _machine = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The stored raw user PATH. Null models "couldn't be read", which must never be written over.</summary>
    public string? RawPath { get; set; } = "";

    /// <summary>The stored raw machine PATH. Read-only in production, so there's no write counter.</summary>
    public string? RawMachinePath { get; set; } = "";

    /// <summary>How many times the PATH was written — so a no-op edit can be proved to be a no-op.</summary>
    public int PathWrites { get; private set; }

    /// <summary>Set a variable at user scope (the only scope production code writes).</summary>
    public FakeEnvironmentEditor WithVariable(string name, string value)
    {
        _user[name] = value;
        return this;
    }

    /// <summary>Set a variable at machine scope — as an Android Studio installer would.</summary>
    public FakeEnvironmentEditor WithMachineVariable(string name, string value)
    {
        _machine[name] = value;
        return this;
    }

    public FakeEnvironmentEditor WithPath(string? raw)
    {
        RawPath = raw;
        return this;
    }

    public FakeEnvironmentEditor WithMachinePath(string? raw)
    {
        RawMachinePath = raw;
        return this;
    }

    public string? GetUserVariable(string name) => Lookup(_user, name);

    public string? GetMachineVariable(string name) => Lookup(_machine, name);

    public void SetUserVariable(string name, string? value)
    {
        if (string.IsNullOrEmpty(value)) _user.Remove(name);
        else _user[name] = value;
    }

    public string? ReadRawUserPath() => RawPath;

    public string? ReadRawMachinePath() => RawMachinePath;

    public void WriteRawUserPath(string value)
    {
        RawPath = value;
        PathWrites++;
    }

    static string? Lookup(Dictionary<string, string> scope, string name)
        => scope.TryGetValue(name, out var value) && value.Length > 0 ? value : null;
}
