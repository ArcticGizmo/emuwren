using System.Text.RegularExpressions;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Emulator;

/// <summary>
/// Talks to devices through <c>adb</c>: what's attached, which AVD each emulator is, screenshots, and
/// properties. adb's exit codes <i>are</i> meaningful (unlike the Android CLI's), so they're used here.
/// </summary>
/// <param name="serverGuard">Used only to answer "is the adb server already up?" without starting it. Null
/// means "don't care", which is right for the interactive paths that want a server anyway.</param>
public sealed class AdbService(IProcessRunner runner, SdkTools tools, AdbServerGuard? serverGuard = null)
{
    /// <summary>Splits a <c>devices -l</c> row: serial, state, then <c>key:value</c> pairs.</summary>
    static readonly Regex DeviceRow = new(@"^(?<serial>\S+)\s+(?<state>\S+)(?<rest>.*)$", RegexOptions.Compiled);

    /// <summary>
    /// Everything adb can see, emulators and handsets alike. Each emulator's AVD name is resolved with a
    /// follow-up <c>emu avd name</c>, because <c>devices -l</c> doesn't carry it.
    /// </summary>
    /// <param name="startServerIfStopped">
    /// When false, returns nothing rather than running adb at all if the server isn't already up.
    ///
    /// This matters more than it looks. <c>adb devices</c> <b>starts the adb server</b> as a side effect, so
    /// an innocent "what's connected?" check leaves an <c>adb.exe</c> running out of <c>platform-tools</c> —
    /// which then locks the SDK against deletion. Teardown passes false so that inspecting the machine can't
    /// create the very problem it's checking for.
    /// </param>
    public IReadOnlyList<RunningAvd> Devices(
        CancellationToken cancellationToken = default, bool startServerIfStopped = true)
    {
        var adb = tools.AdbPath;
        if (adb is null) return [];

        if (!startServerIfStopped && serverGuard is { } guard && !guard.Status().Running)
            return [];

        var result = runner.Run(adb, ["devices", "-l"], cancellationToken: cancellationToken);
        if (!result.Success) return [];

        var devices = new List<RunningAvd>();
        foreach (var line in result.OutLines)
        {
            // Skip the banner and any daemon chatter.
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith('*')) continue;

            if (DeviceRow.Match(line) is not { Success: true } m) continue;

            var serial = m.Groups["serial"].Value;
            var state = m.Groups["state"].Value;
            var model = Field(m.Groups["rest"].Value, "model");

            var device = new RunningAvd(serial, state, null, model);
            // Only an emulator has an AVD name, and only once it's actually up — asking an offline one
            // just times out.
            var avdName = device is { IsEmulator: true, Ready: true }
                ? AvdName(serial, cancellationToken)
                : null;

            devices.Add(device with { AvdName = avdName });
        }
        return devices;
    }

    /// <summary>Which AVD the emulator on <paramref name="serial"/> is running, or null.</summary>
    public string? AvdName(string serial, CancellationToken cancellationToken = default)
    {
        var adb = tools.AdbPath;
        if (adb is null) return null;

        try
        {
            var result = runner.Run(adb, ["-s", serial, "emu", "avd", "name"], cancellationToken: cancellationToken);
            if (!result.Success) return null;

            // Replies with the name then "OK"; take the first line that isn't the acknowledgement.
            return result.OutLines.FirstOrDefault(l => !l.Equals("OK", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>A device property, e.g. <c>ro.build.version.sdk</c>.</summary>
    public string? GetProperty(string serial, string property, CancellationToken cancellationToken = default)
    {
        var result = runner.Run(tools.RequireAdb(), ["-s", serial, "shell", "getprop", property],
            cancellationToken: cancellationToken);
        return result.Success ? result.OutLines.FirstOrDefault() : null;
    }

    /// <summary>
    /// The handful of properties worth showing on a Debug tab: build, API level, fingerprint, ABI.
    /// Missing ones are simply absent from the result.
    /// </summary>
    public IReadOnlyDictionary<string, string> DeviceProperties(
        string serial, CancellationToken cancellationToken = default)
    {
        string[] wanted =
        [
            "ro.build.version.release",
            "ro.build.version.sdk",
            "ro.product.cpu.abi",
            "ro.product.model",
            "ro.build.fingerprint",
            "ro.kernel.qemu",
        ];

        var properties = new Dictionary<string, string>();
        foreach (var property in wanted)
        {
            if (GetProperty(serial, property, cancellationToken) is { Length: > 0 } value)
                properties[property] = value;
        }
        return properties;
    }

    /// <summary>
    /// Capture the screen to <paramref name="destination"/> as a PNG.
    /// </summary>
    /// <remarks>
    /// Uses <c>exec-out screencap -p</c> rather than <c>shell</c>: the shell transport mangles the binary
    /// stream by translating newlines, which produces a corrupt PNG. <c>exec-out</c> is a raw pipe.
    /// The bytes are read here rather than through the streaming runner, since they aren't text.
    /// </remarks>
    public void Screenshot(string serial, string destination, CancellationToken cancellationToken = default)
    {
        var adb = tools.RequireAdb();
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = adb,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-s", serial, "exec-out", "screencap", "-p" })
            psi.ArgumentList.Add(arg);

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        using var process = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("Couldn't start adb to take a screenshot.");
        using (var file = File.Create(destination))
            process.StandardOutput.BaseStream.CopyTo(file);

        process.WaitForExitAsync(cancellationToken).GetAwaiter().GetResult();

        if (process.ExitCode != 0 || new FileInfo(destination).Length == 0)
        {
            try { File.Delete(destination); } catch { /* nothing useful to keep */ }
            throw new InvalidOperationException($"adb couldn't capture the screen (exit {process.ExitCode}).");
        }
    }

    /// <summary>Clear the device's log buffer.</summary>
    public void ClearLogcat(string serial, CancellationToken cancellationToken = default)
        => runner.Run(tools.RequireAdb(), ["-s", serial, "logcat", "-c"], cancellationToken: cancellationToken);

    /// <summary>
    /// Stream logcat until cancelled, handing each line to <paramref name="onLine"/>. Blocking — the caller
    /// runs it on a background thread and cancels to stop it.
    /// </summary>
    public void StreamLogcat(
        string serial, Action<string> onLine, CancellationToken cancellationToken)
    {
        // -v time gives a parseable "MM-DD hh:mm:ss.mmm L/tag(pid): message" prefix.
        runner.Run(tools.RequireAdb(), ["-s", serial, "logcat", "-v", "time"],
            cancellationToken: cancellationToken, onOutput: onLine);
    }

    /// <summary>Pull a <c>key:value</c> field out of the tail of a <c>devices -l</c> row.</summary>
    static string? Field(string rest, string key)
    {
        foreach (var token in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = token.IndexOf(':');
            if (colon <= 0) continue;
            if (token[..colon].Equals(key, StringComparison.OrdinalIgnoreCase))
                return token[(colon + 1)..];
        }
        return null;
    }
}
