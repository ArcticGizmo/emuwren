using Emuwren.Core.Env;
using Emuwren.Core.Processes;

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

    /// <summary>
    /// What a machine-scope write should pretend the UAC prompt did. Defaults to the user accepting; set it
    /// to <see cref="ElevationOutcome.Declined"/> to exercise the "changed their mind" path.
    /// </summary>
    public ElevationOutcome MachineWriteOutcome { get; set; } = ElevationOutcome.Completed;

    /// <summary>Exit code the elevated command reports, when it runs at all.</summary>
    public int MachineWriteExitCode { get; set; }

    /// <summary>Machine-scope writes attempted, in order — so a declined prompt can be shown to write nothing.</summary>
    public List<(string Name, string? Value)> MachineWrites { get; } = [];

    public string? GetUserVariable(string name) => Lookup(_user, name);

    public string? GetMachineVariable(string name) => Lookup(_machine, name);

    public ElevationResult SetMachineVariable(string name, string? value)
    {
        MachineWrites.Add((name, value));

        // Mirror the real editor: nothing to delete means no prompt and no work.
        if (string.IsNullOrEmpty(value) && Lookup(_machine, name) is null)
            return new ElevationResult(ElevationOutcome.Completed, 0);

        if (MachineWriteOutcome != ElevationOutcome.Completed)
            return new ElevationResult(MachineWriteOutcome, -1,
                MachineWriteOutcome == ElevationOutcome.Failed ? "elevation failed" : null);

        if (MachineWriteExitCode == 0)
        {
            if (string.IsNullOrEmpty(value)) _machine.Remove(name);
            else _machine[name] = value;
        }

        return new ElevationResult(ElevationOutcome.Completed, MachineWriteExitCode);
    }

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
