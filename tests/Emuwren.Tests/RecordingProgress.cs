namespace Emuwren.Tests;

/// <summary>
/// An <see cref="IProgress{T}"/> that records on the calling thread.
/// </summary>
/// <remarks>
/// <b>Not</b> <see cref="Progress{T}"/>, which is what production uses and which is deliberately
/// asynchronous: it posts to the captured <see cref="SynchronizationContext"/>, or to the thread pool
/// when there isn't one. A test has no synchronisation context, so reports land whenever the pool gets
/// round to them — usually before the assertions, occasionally not. That's a flake that only shows up
/// under load, which is the worst kind.
/// </remarks>
public sealed class RecordingProgress<T> : IProgress<T>
{
    readonly List<T> _reports = [];
    readonly Lock _gate = new();

    /// <summary>Everything reported so far, in order.</summary>
    public IReadOnlyList<T> Reports
    {
        get { lock (_gate) return _reports.ToArray(); }
    }

    public void Report(T value)
    {
        lock (_gate) _reports.Add(value);
    }
}
