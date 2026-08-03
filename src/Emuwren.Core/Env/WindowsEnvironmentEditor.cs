using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Emuwren.Core.Processes;
using Microsoft.Win32;

namespace Emuwren.Core.Env;

/// <summary>
/// The real <see cref="IEnvironmentEditor"/>, over <c>HKCU\Environment</c>.
/// </summary>
/// <remarks>
/// Ordinary variables go through <see cref="Environment.SetEnvironmentVariable(string,string,EnvironmentVariableTarget)"/>,
/// which writes the registry <i>and</i> broadcasts the change for us. <c>PATH</c> can't use that API at
/// all — its getter expands <c>%VARS%</c> (see <see cref="IEnvironmentEditor.ReadRawUserPath"/>) — so
/// <c>PATH</c> is read and written through the registry directly, and the broadcast is done by hand.
/// </remarks>
/// <param name="elevation">Runs the machine-scope writes through UAC. Null on a non-Windows host or in a
/// test, in which case <see cref="SetMachineVariable"/> reports that it can't elevate rather than
/// pretending to have worked.</param>
[SupportedOSPlatform("windows")]
public sealed class WindowsEnvironmentEditor(IElevationRunner? elevation = null) : IEnvironmentEditor
{
    const string EnvironmentKey = "Environment";
    const string PathValueName = "Path";

    /// <summary>Where Windows keeps machine-wide environment variables.</summary>
    const string MachineEnvironmentKey =
        @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    /// <summary>The registry path <c>reg.exe</c> wants for the machine environment block.</summary>
    const string MachineEnvironmentRegPath = @"HKLM\" + MachineEnvironmentKey;

    public string? GetUserVariable(string name)
        => Blank(Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User));

    public string? GetMachineVariable(string name)
        => Blank(Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine));

    public void SetUserVariable(string name, string? value)
        => Environment.SetEnvironmentVariable(
            name,
            string.IsNullOrEmpty(value) ? null : value,
            EnvironmentVariableTarget.User);

    /// <summary>
    /// Write a machine-wide variable through UAC.
    /// </summary>
    /// <remarks>
    /// Deliberately shells out to the Windows built-ins <c>setx</c> and <c>reg</c> rather than re-launching
    /// Emuwren elevated with a special argument. Re-launching would mean adding a mutating headless entry
    /// point, which is exactly the thing CLAUDE.md forbids for teardown — a command line that edits the
    /// machine environment is a command line something can call by accident. These two tools already exist,
    /// already do the job, and add no new surface to this app.
    ///
    /// <c>setx</c> can't delete a variable (an empty value leaves an empty one behind, which is worse than
    /// absent), so clearing goes through <c>reg delete</c> instead. Neither broadcasts reliably for our
    /// purposes, so the change is announced from here afterwards.
    /// </remarks>
    public ElevationResult SetMachineVariable(string name, string? value)
    {
        if (elevation is null)
            return new ElevationResult(ElevationOutcome.Failed, -1,
                "Emuwren can't request administrator rights in this context.");

        var clearing = string.IsNullOrEmpty(value);

        // Nothing to delete: report success rather than raising a UAC prompt to do nothing.
        if (clearing && GetMachineVariable(name) is null)
            return new ElevationResult(ElevationOutcome.Completed, 0);

        var result = clearing
            ? elevation.Run("reg.exe", ["delete", MachineEnvironmentRegPath, "/F", "/V", name])
            : elevation.Run("setx.exe", [name, value!, "/M"]);

        if (result.Outcome != ElevationOutcome.Completed) return result;

        // The only trustworthy check: read it back. An elevated run gives an exit code and nothing else.
        var now = GetMachineVariable(name);
        var applied = clearing ? now is null : string.Equals(now, value, StringComparison.OrdinalIgnoreCase);
        if (!applied)
            return result with
            {
                Outcome = ElevationOutcome.Failed,
                Error = clearing
                    ? $"{name} is still set machine-wide to “{now}”."
                    : $"{name} reads back as “{now ?? "(unset)"}” rather than “{value}”.",
            };

        BroadcastEnvironmentChange();
        return result;
    }

    public string? ReadRawUserPath() => ReadRawPath(Registry.CurrentUser, EnvironmentKey);

    public string? ReadRawMachinePath() => ReadRawPath(Registry.LocalMachine, MachineEnvironmentKey);

    static string? ReadRawPath(RegistryKey hive, string subKey)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey, writable: false);
            // DoNotExpandEnvironmentNames is the point of this whole method: without it, a REG_EXPAND_SZ
            // PATH comes back with every %VAR% already substituted, and writing that back would bake
            // other applications' variables into literal paths.
            return key?.GetValue(PathValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Null means "couldn't read", which callers must treat as "don't write" — an empty string
            // here would look like an empty PATH and invite us to overwrite it with one entry.
            return null;
        }
    }

    static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    public void WriteRawUserPath(string value)
    {
        using var key = Registry.CurrentUser.OpenSubKey(EnvironmentKey, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(EnvironmentKey);

        // REG_EXPAND_SZ whenever the value contains a %VAR% — including the entry Emuwren itself adds,
        // %ANDROID_HOME%\platform-tools, which is stored unexpanded on purpose so it follows ANDROID_HOME
        // if that ever moves. Storing it as a plain string would leave Windows handing out a literal "%".
        var kind = value.Contains('%') ? RegistryValueKind.ExpandString : RegistryValueKind.String;
        key.SetValue(PathValueName, value, kind);

        BroadcastEnvironmentChange();
    }

    /// <summary>
    /// Tell the shell the environment block changed, so processes started afterwards inherit it. A
    /// registry write alone is invisible until logoff; this is what makes a new terminal see the change.
    /// Already-running processes (including Emuwren) never see it either way.
    /// </summary>
    static void BroadcastEnvironmentChange()
    {
        try
        {
            SendMessageTimeout(HwndBroadcast, WmSettingChange, IntPtr.Zero, "Environment",
                SmtoAbortIfHung, timeoutMs: 1000, out _);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // The write already succeeded; failing to announce it only delays visibility to new
            // processes. Never worth failing the user's action over.
        }
    }

    const int WmSettingChange = 0x001A;
    const int SmtoAbortIfHung = 0x0002;
    static readonly IntPtr HwndBroadcast = new(0xFFFF);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, int msg, IntPtr wParam, string lParam, int flags, int timeoutMs, out IntPtr result);
}
