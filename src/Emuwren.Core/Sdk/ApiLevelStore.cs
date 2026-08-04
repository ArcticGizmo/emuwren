using Emuwren.Core.Store;

namespace Emuwren.Core.Sdk;

/// <summary>
/// A tiny persisted list of the system-image API levels the SDK offers, refreshed every time packages are
/// fetched (see <see cref="SdkService.List"/>). The Projects "define emulator" dropdown reads this instead
/// of re-deriving the whole ~600-package catalogue on the UI thread — cheap, and populated the first time
/// the SDK page (or Home's setup) lists packages.
/// </summary>
public sealed class ApiLevelStore(IEmuwrenPaths paths)
{
    /// <summary>The cached API levels, newest first, or empty when nothing's been fetched yet.</summary>
    /// <remarks>Never throws — it feeds a dropdown, and a missing or unreadable file just means "use the
    /// fallback list".</remarks>
    public IReadOnlyList<string> Read()
    {
        try { return JsonFile.Read<string[]>(paths.ApiLevelsFile) ?? []; }
        catch { return []; }
    }

    /// <summary>Persist the API levels. Never throws, for the same reason the cache does not.</summary>
    public void Write(IReadOnlyList<string> levels)
    {
        try { JsonFile.Write(paths.ApiLevelsFile, levels.ToArray()); }
        catch { /* a convenience file that won't write just means the dropdown falls back next time */ }
    }
}
