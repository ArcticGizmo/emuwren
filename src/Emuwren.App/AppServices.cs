using Emuwren.Core.Processes;
using Emuwren.Core.Settings;
using Emuwren.Core.Store;

namespace Emuwren.App;

/// <summary>
/// Composition root: wires the real <c>Emuwren.Core</c> graph the UI drives. The UI holds only these
/// services and never re-implements logic. All calls are synchronous/blocking (they shell out to the
/// Android CLI and adb), so ViewModels run them via <see cref="RunAsync"/> off the UI thread.
/// </summary>
public sealed class AppServices
{
    public IEmuwrenPaths Paths { get; }
    public ISettingsStore Settings { get; }

    /// <summary>The process runner every service shells out through — held so ViewModels can too.</summary>
    public IProcessRunner Runner { get; }

    /// <param name="root">Store root; null means this profile's real store.</param>
    /// <param name="runner">Overrides the process runner (tests and headless renders supply a fake, so
    /// nothing actually shells out).</param>
    public AppServices(string? root = null, IProcessRunner? runner = null)
    {
        Paths = new EmuwrenPaths(root);
        Settings = new FileSettingsStore(Paths);
        Runner = runner ?? new ProcessRunner();
    }

    /// <summary>
    /// Raised after any mutation that other surfaces care about — an SDK package installed, an
    /// environment variable written, an AVD created — so state-driven pages (Home's status checks)
    /// can refresh without polling. A lightweight in-process signal, not a filesystem watch.
    /// </summary>
    public event Action? StateChanged;

    /// <summary>Announce that the machine's Android state changed.</summary>
    public void NotifyStateChanged() => StateChanged?.Invoke();

    /// <summary>Run a blocking Core call on a background thread (keeps the UI responsive).</summary>
    public static Task<T> RunAsync<T>(Func<T> work) => Task.Run(work);

    public static Task RunAsync(Action work) => Task.Run(work);
}
