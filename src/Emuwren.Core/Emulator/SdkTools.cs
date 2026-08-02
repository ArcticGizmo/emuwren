using Emuwren.Core.Env;
using Emuwren.Core.Processes;

namespace Emuwren.Core.Emulator;

/// <summary>Thrown when an SDK binary Emuwren needs isn't there.</summary>
public sealed class SdkToolMissingException(string tool, string? searched)
    : Exception(searched is { Length: > 0 }
        ? $"Couldn't find {tool}. Looked under {searched} — install the package from the SDK page."
        : $"Couldn't find {tool}, because ANDROID_HOME isn't set. Fix that on Home first.")
{
    /// <summary>Which tool was missing, for the UI to name.</summary>
    public string Tool { get; } = tool;
}

/// <summary>
/// Finds the SDK's own binaries — <c>adb.exe</c> and <c>emulator.exe</c> — under the SDK root.
/// </summary>
/// <remarks>
/// The Android CLI doesn't expose device state, logcat, screenshots, or AVD hardware, so the "configure and
/// debug" half of Emuwren's emulator support goes straight to these. They live at fixed places under the
/// SDK root, so this is a path join plus an existence check rather than a search.
/// </remarks>
public sealed class SdkTools(EnvironmentService environment, IFileProbe probe, Func<string?>? sdkOverride = null)
{
    /// <summary>The SDK root: the user's explicit override if there is one, else <c>ANDROID_HOME</c>.</summary>
    public string? SdkRoot =>
        sdkOverride?.Invoke() is { Length: > 0 } over
            ? over
            : environment.Read().AndroidHome;

    /// <summary><c>adb.exe</c>, or null if it isn't there.</summary>
    public string? AdbPath => Tool(Path.Combine("platform-tools", "adb.exe"));

    /// <summary><c>emulator.exe</c>, or null if it isn't there.</summary>
    public string? EmulatorPath => Tool(Path.Combine("emulator", "emulator.exe"));

    /// <summary>
    /// The emulator's <c>hardware-properties.ini</c> — the schema for an AVD's config.ini keys — or null if
    /// the emulator package isn't installed.
    /// </summary>
    public string? HardwarePropertiesPath => Tool(Path.Combine("emulator", "lib", "hardware-properties.ini"));

    public bool HasAdb => AdbPath is not null;
    public bool HasEmulator => EmulatorPath is not null;

    /// <summary><c>adb.exe</c>'s path, or a legible exception naming what to install.</summary>
    public string RequireAdb() => AdbPath ?? throw Missing("adb", "platform-tools");

    /// <summary><c>emulator.exe</c>'s path, or a legible exception naming what to install.</summary>
    public string RequireEmulator() => EmulatorPath ?? throw Missing("the emulator", "emulator");

    string? Tool(string relative)
    {
        if (SdkRoot is not { Length: > 0 } root) return null;
        var path = Path.Combine(root, relative);
        return probe.FileExists(path) ? path : null;
    }

    SdkToolMissingException Missing(string tool, string package)
        => new(tool, SdkRoot is { Length: > 0 } root ? Path.Combine(root, package) : null);
}
