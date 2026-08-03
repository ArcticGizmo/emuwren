using Emuwren.Core.Store;

namespace Emuwren.Core.Settings;

/// <summary>Reads and writes <see cref="EmuwrenSettings"/> from the store.</summary>
public interface ISettingsStore
{
    /// <summary>Current settings, or defaults if none have been saved.</summary>
    EmuwrenSettings Get();

    /// <summary>Validate and persist. Throws <see cref="ArgumentException"/> on invalid values.</summary>
    void Save(EmuwrenSettings settings);
}

/// <summary>File-backed <see cref="ISettingsStore"/> (one JSON file at <see cref="IEmuwrenPaths.SettingsFile"/>).</summary>
public sealed class FileSettingsStore(IEmuwrenPaths paths) : ISettingsStore
{
    public EmuwrenSettings Get() => JsonFile.Read<EmuwrenSettings>(paths.SettingsFile) ?? new EmuwrenSettings();

    public void Save(EmuwrenSettings settings)
    {
        Validate(settings);
        JsonFile.Write(paths.SettingsFile, settings.Clone());
    }

    /// <summary>Throws with a user-facing message if the settings can't be applied.</summary>
    public static void Validate(EmuwrenSettings s)
    {
        if (s.LogcatBufferLines < EmuwrenSettings.MinLogcatBufferLines ||
            s.LogcatBufferLines > EmuwrenSettings.MaxLogcatBufferLines)
        {
            throw new ArgumentException(
                $"the logcat buffer must be between {EmuwrenSettings.MinLogcatBufferLines} and " +
                $"{EmuwrenSettings.MaxLogcatBufferLines} lines");
        }

        if (s.SdkPathOverride is { Length: > 0 } path && !Directory.Exists(path))
            throw new ArgumentException($"the SDK path “{path}” doesn't exist");
    }
}
