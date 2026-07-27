using Emuwren.Core.Store;

namespace Emuwren.Tests;

/// <summary>
/// A throwaway store root under the temp directory, deleted on dispose — so a test never reads or
/// writes the real <c>%LOCALAPPDATA%\emuwren</c>.
/// </summary>
public sealed class TempStore : IDisposable
{
    public TempStore()
    {
        Root = Path.Combine(Path.GetTempPath(), "emuwren-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Paths = new EmuwrenPaths(Root);
    }

    public string Root { get; }
    public IEmuwrenPaths Paths { get; }

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
        catch { /* a locked temp dir isn't a test failure */ }
    }
}
