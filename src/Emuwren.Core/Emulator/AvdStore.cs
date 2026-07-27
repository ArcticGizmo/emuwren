namespace Emuwren.Core.Emulator;

/// <summary>
/// Reads and writes the AVDs on disk.
/// </summary>
/// <remarks>
/// The directory is read <b>directly</b> rather than by asking a tool, because it's the authoritative
/// source and the tools are unreliable about it: <c>emulator -list-avds</c> returns nothing at all on a
/// stock Windows box, since it looks for AVDs under <c>ANDROID_AVD_HOME</c> or <c>HOME</c> and Windows sets
/// neither. Reading the folder also gets each AVD's full configuration in the same pass, which no command
/// exposes.
///
/// The layout, per AVD:
/// <code>
/// %USERPROFILE%\.android\avd\medium_phone.ini        → path=…, target=android-36
/// %USERPROFILE%\.android\avd\medium_phone.avd\config.ini  → the ~45 hardware keys
/// </code>
/// </remarks>
public sealed class AvdStore
{
    /// <summary>The variable <c>emulator.exe</c> reads to find AVDs — set explicitly when invoking it.</summary>
    public const string AvdHomeVar = "ANDROID_AVD_HOME";

    /// <param name="root">The AVD directory. Null means the real one for this user.</param>
    public AvdStore(string? root = null) => Root = root ?? DefaultRoot();

    /// <summary>The directory holding <c>&lt;name&gt;.ini</c> and <c>&lt;name&gt;.avd</c> for each AVD.</summary>
    public string Root { get; }

    /// <summary><c>%ANDROID_AVD_HOME%</c> if set, else <c>%USERPROFILE%\.android\avd</c>.</summary>
    public static string DefaultRoot()
    {
        if (Environment.GetEnvironmentVariable(AvdHomeVar) is { Length: > 0 } explicitHome)
            return explicitHome;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android", "avd");
    }

    /// <summary>
    /// The environment every <c>emulator.exe</c> invocation needs, so it looks in the same place this store
    /// does instead of finding nothing.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolEnvironment => new Dictionary<string, string>
    {
        [AvdHomeVar] = Root,
    };

    /// <summary>Every AVD on disk, by name. Returns empty when the directory doesn't exist.</summary>
    public IReadOnlyList<AvdInfo> List()
    {
        if (!Directory.Exists(Root)) return [];

        var avds = new List<AvdInfo>();
        foreach (var pointer in SafeFiles(Root, "*.ini"))
        {
            if (Load(Path.GetFileNameWithoutExtension(pointer)) is { } avd)
                avds.Add(avd);
        }
        return avds.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>One AVD by name, or null if it isn't there (or can't be read).</summary>
    public AvdInfo? Load(string name)
    {
        try
        {
            var pointerPath = PointerPath(name);
            if (!File.Exists(pointerPath)) return null;

            var pointer = IniFile.Parse(File.ReadAllText(pointerPath));
            // The pointer's `path` is authoritative — an AVD's data can live outside the AVD home.
            var directory = pointer.Get("path") is { Length: > 0 } p ? p : ConfigDirectory(name);

            var configPath = Path.Combine(directory, "config.ini");
            var config = File.Exists(configPath)
                ? IniFile.Parse(File.ReadAllText(configPath))
                : IniFile.Empty();

            return new AvdInfo(
                Name: name,
                DisplayName: config.Get("avd.ini.displayname") is { Length: > 0 } display ? display : name,
                Target: pointer.Get("target"),
                Abi: config.Get("abi.type"),
                SystemImage: config.Get("image.sysdir.1"),
                DeviceProfile: config.Get("hw.device.name"),
                PlayStore: string.Equals(config.Get("PlayStore.enabled"), "true", StringComparison.OrdinalIgnoreCase),
                Hardware: AvdHardware.From(config),
                Directory: directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // One unreadable AVD shouldn't take the whole list down.
            return null;
        }
    }

    /// <summary>
    /// Write hardware settings into an AVD's <c>config.ini</c>, backing the original up first. Only the keys
    /// <see cref="AvdHardware"/> owns are touched; everything else survives byte-for-byte.
    /// </summary>
    /// <exception cref="ArgumentException">The settings are out of range.</exception>
    /// <exception cref="InvalidOperationException">The AVD or its config file is missing.</exception>
    public void SaveHardware(string name, AvdHardware hardware)
    {
        hardware.Validate();

        if (Load(name) is not { } avd)
            throw new InvalidOperationException($"There's no AVD called “{name}”.");

        var configPath = Path.Combine(avd.Directory, "config.ini");
        if (!File.Exists(configPath))
            throw new InvalidOperationException($"“{name}” has no config.ini at {avd.Directory}.");

        var config = IniFile.Parse(File.ReadAllText(configPath));
        hardware.ApplyTo(config);

        // Keep one backup beside the file. Hand-editing an AVD's config is the sort of thing you want to be
        // able to undo, and the emulator ignores the .bak.
        var backup = configPath + ".emuwren.bak";
        try { File.Copy(configPath, backup, overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best-effort */ }

        File.WriteAllText(configPath, config.ToText());
    }

    /// <summary>The <c>&lt;name&gt;.ini</c> pointer file.</summary>
    public string PointerPath(string name) => Path.Combine(Root, name + ".ini");

    /// <summary>The conventional <c>&lt;name&gt;.avd</c> directory (the pointer may say otherwise).</summary>
    public string ConfigDirectory(string name) => Path.Combine(Root, name + ".avd");

    static IReadOnlyList<string> SafeFiles(string directory, string pattern)
    {
        try { return Directory.GetFiles(directory, pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
