namespace Emuwren.Core.Emulator;

/// <summary>
/// One desired <c>config.ini</c> line from the advanced editor: a key with its value, and whether it should
/// be commented out (<c>#key=value</c>, kept but ignored) or live (<c>key=value</c>).
/// </summary>
public sealed record ConfigEdit(string Key, string Value, bool Commented);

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

        BackUp(configPath);
        File.WriteAllText(configPath, config.ToText());
    }

    /// <summary>
    /// Apply a hardware change and arbitrary <c>config.ini</c> edits in a single pass — the editor's one Save.
    /// The file is read, backed up and written once, so <c>config.ini.emuwren.bak</c> is the true pre-edit
    /// original rather than an intermediate. Hardware keys are applied first and the <paramref name="edits"/>
    /// layered on top (so they win on any overlap); a commented edit writes <c>#key=value</c>.
    /// </summary>
    /// <exception cref="ArgumentException">The hardware settings are out of range.</exception>
    /// <exception cref="InvalidOperationException">The AVD or its config file is missing.</exception>
    public void SaveEdit(string name, AvdHardware hardware, IReadOnlyList<ConfigEdit> edits)
    {
        hardware.Validate();

        if (Load(name) is not { } avd)
            throw new InvalidOperationException($"There's no AVD called “{name}”.");

        var configPath = Path.Combine(avd.Directory, "config.ini");
        if (!File.Exists(configPath))
            throw new InvalidOperationException($"“{name}” has no config.ini at {avd.Directory}.");

        var config = IniFile.Parse(File.ReadAllText(configPath));
        hardware.ApplyTo(config);
        foreach (var edit in edits)
            config.SetLine(edit.Key, edit.Value, edit.Commented);

        BackUp(configPath);
        File.WriteAllText(configPath, config.ToText());
    }

    /// <summary>
    /// Apply arbitrary <c>config.ini</c> edits to a stopped AVD — the "edit any setting" escape hatch behind
    /// the advanced editor. Each <see cref="ConfigEdit"/> upserts its key to a live <c>key=value</c> line or,
    /// when <see cref="ConfigEdit.Commented"/>, a <c>#key=value</c> one, replacing whichever form is already
    /// there. Everything goes through <see cref="IniFile"/>, so keys not in <paramref name="edits"/>, prose
    /// comments and blank lines all survive, and the original is backed up first.
    /// </summary>
    /// <exception cref="InvalidOperationException">The AVD or its config file is missing.</exception>
    public void SaveConfig(string name, IReadOnlyList<ConfigEdit> edits)
    {
        if (Load(name) is not { } avd)
            throw new InvalidOperationException($"There's no AVD called “{name}”.");

        var configPath = Path.Combine(avd.Directory, "config.ini");
        if (!File.Exists(configPath))
            throw new InvalidOperationException($"“{name}” has no config.ini at {avd.Directory}.");

        var config = IniFile.Parse(File.ReadAllText(configPath));
        foreach (var edit in edits)
            config.SetLine(edit.Key, edit.Value, edit.Commented);

        BackUp(configPath);
        File.WriteAllText(configPath, config.ToText());
    }

    /// <summary>
    /// Synthesise a new AVD from a blueprint: write the <c>&lt;name&gt;.avd\config.ini</c> and its
    /// <c>&lt;name&gt;.ini</c> pointer, then confirm it by reading it back. No tool is involved — the Android
    /// CLI can't create with this much control and there's no <c>avdmanager</c> to lean on — so this is pure
    /// disk I/O, and success is judged by <see cref="Load"/> returning the device, not by any exit code.
    /// </summary>
    /// <returns>The AVD as read back off disk.</returns>
    /// <exception cref="ArgumentException">The blueprint is invalid.</exception>
    /// <exception cref="InvalidOperationException">An AVD of that name already exists, or the write didn't
    /// produce a readable device.</exception>
    public AvdInfo Create(AvdBlueprint blueprint)
    {
        blueprint.Validate();

        var name = blueprint.Name;
        if (File.Exists(PointerPath(name)) || Directory.Exists(ConfigDirectory(name)))
            throw new InvalidOperationException($"An AVD called “{name}” already exists.");

        var config = BuildConfig(blueprint);
        var directory = ConfigDirectory(name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "config.ini"), config);

        File.WriteAllText(PointerPath(name),
            $"avd.ini.encoding=UTF-8{Environment.NewLine}" +
            $"path={directory}{Environment.NewLine}" +
            $"path.rel=avd/{name}.avd{Environment.NewLine}" +
            $"target={blueprint.Image.Target}{Environment.NewLine}");

        return Load(name)
            ?? throw new InvalidOperationException(
                $"Wrote “{name}” but couldn't read it back from {directory}.");
    }

    /// <summary>
    /// Assemble a new AVD's <c>config.ini</c> text: the device's hardware seed, the fixed identity keys, the
    /// image facets, then any resource and raw overrides — with later layers winning. Keys are written in
    /// ordinal order, which is how the emulator writes them, so the file reads like a real one.
    /// </summary>
    static string BuildConfig(AvdBlueprint blueprint)
    {
        var image = blueprint.Image;
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, value) in blueprint.Device.Seed()) values[key] = value;

        values["AvdId"] = blueprint.Name;
        values["avd.ini.displayname"] = blueprint.EffectiveDisplayName;
        values["avd.ini.encoding"] = "UTF-8";

        values["abi.type"] = image.Abi;
        values["hw.cpu.arch"] = image.CpuArch;
        values["image.sysdir.1"] = image.SysDir;
        values["tag.id"] = image.Variant;
        values["tag.ids"] = image.Variant;
        values["tag.display"] = image.TagDisplay;
        values["tag.displaynames"] = image.TagDisplay;
        values["PlayStore.enabled"] = image.PlayStore ? "true" : "false";
        values["target"] = image.Target;

        if (blueprint.RamMb is { } ram) values[AvdHardware.RamKey] = Int(ram);
        if (blueprint.HeapMb is { } heap) values[AvdHardware.HeapKey] = Int(heap);
        if (blueprint.Cores is { } cores) values[AvdHardware.CoresKey] = Int(cores);

        if (blueprint.Extra is { } extra)
            foreach (var (key, value) in extra) values[key] = value;

        return string.Concat(values.Select(kv => $"{kv.Key}={kv.Value}{Environment.NewLine}"));
    }

    static string Int(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Copy a config.ini to a <c>.emuwren.bak</c> beside it before overwriting — hand-editing an AVD's config
    /// is exactly the sort of thing you want to be able to undo, and the emulator ignores the backup.
    /// </summary>
    static void BackUp(string configPath)
    {
        try { File.Copy(configPath, configPath + ".emuwren.bak", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>
    /// Every <c>config.ini</c> key/value for an AVD, in file order — what the Configure tab's advanced
    /// editor lists. Empty when the AVD or its config can't be read.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> ReadConfig(string name)
    {
        if (Load(name) is not { } avd) return [];

        var configPath = Path.Combine(avd.Directory, "config.ini");
        if (!File.Exists(configPath)) return [];

        try
        {
            var config = IniFile.Parse(File.ReadAllText(configPath));
            return config.Keys.Select(k => new KeyValuePair<string, string>(k, config.Get(k) ?? "")).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The commented-out <c>key=value</c> lines of an AVD's <c>config.ini</c> (<c>#key=value</c>), in file
    /// order — shown read-only in the advanced editor so a disabled setting stays visible and its value is
    /// recoverable. Empty when the AVD or its config can't be read.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> ReadCommentedConfig(string name)
    {
        if (Load(name) is not { } avd) return [];

        var configPath = Path.Combine(avd.Directory, "config.ini");
        if (!File.Exists(configPath)) return [];

        try
        {
            var config = IniFile.Parse(File.ReadAllText(configPath));
            return config.CommentedEntries
                .Select(e => new KeyValuePair<string, string>(e.Key, e.Value)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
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
