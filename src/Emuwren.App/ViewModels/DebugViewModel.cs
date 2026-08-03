using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Emulator;

namespace Emuwren.App.ViewModels;

/// <summary>
/// A standalone debug window for one running device: live logcat (filtered by level and text) and a
/// snapshot of the device's properties, both over adb for a fixed serial. It is deliberately independent of
/// the emulator page's selection — opening it captures the device it was launched for, so the main window
/// can move on and start other emulators without disturbing the stream. The window owns one of these and
/// stops it (<see cref="Close"/>) when it closes.
/// </summary>
public partial class DebugViewModel : ViewModelBase
{
    readonly AppServices _services;
    readonly string _serial;

    /// <summary>Cancels the logcat stream when the window closes or the user stops it.</summary>
    CancellationTokenSource? _logcat;

    /// <summary>Every logcat line received, unfiltered — the filters are applied for display only, so
    /// tightening one and loosening it again doesn't lose history.</summary>
    readonly List<LogcatLine> _log = [];

    public string DeviceName { get; }

    /// <summary>The window title, e.g. "medium_phone_api36 — Debug".</summary>
    public string Title => $"{DeviceName} — Debug";

    /// <summary>
    /// The lines currently shown, after filtering. The view builds the log viewer's text from these; it
    /// refreshes on a throttle off the events below rather than binding, so a chatty stream doesn't rebuild
    /// the whole text per line.
    /// </summary>
    readonly List<LogLineViewModel> _visible = [];
    public IReadOnlyList<LogLineViewModel> VisibleLines => _visible;

    /// <summary>The tail changed (a line arrived, or old ones fell off the cap) — refresh if following.</summary>
    public event Action? LogAppended;

    /// <summary>The visible set changed wholesale (filter change or clear) — rebuild the text now.</summary>
    public event Action? LogReset;

    /// <summary>Scroll the log viewer to the newest line (and resume following it).</summary>
    public event Action? ScrollToEndRequested;

    [ObservableProperty] private bool _isLogging;
    [ObservableProperty] private string _logSearch = "";
    [ObservableProperty] private LogLevel _logLevel = LogLevel.Verbose;

    /// <summary>Wrap long lines instead of scrolling them horizontally. Bound to the toolbar toggle.</summary>
    [ObservableProperty] private bool _wordWrap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    public bool HasMessage => Message.Length > 0;

    public IReadOnlyList<LogLevel> LogLevels =>
        [LogLevel.Verbose, LogLevel.Debug, LogLevel.Info, LogLevel.Warn, LogLevel.Error, LogLevel.Fatal];

    public ObservableCollection<DevicePropertyViewModel> DeviceProperties { get; } = [];

    public DebugViewModel(AppServices services, string serial, string deviceName)
    {
        _services = services;
        _serial = serial;
        DeviceName = deviceName;
    }

    [RelayCommand]
    private async Task StartLogcatAsync()
    {
        if (IsLogging) return;

        _logcat = new CancellationTokenSource();
        var token = _logcat.Token;
        IsLogging = true;

        var buffer = _services.Settings.Get().LogcatBufferLines;

        // IProgress<T> marshals each line onto the UI thread; the stream itself blocks until cancelled,
        // so it has to run on a worker. Awaiting it returns here on the UI thread to clear the flag.
        IProgress<string> sink = new Progress<string>(line => Append(LogcatLine.Parse(line), buffer));
        try
        {
            await Task.Run(() =>
            {
                try { _services.Adb.StreamLogcat(_serial, sink.Report, token); }
                catch (OperationCanceledException) { /* the user stopped it */ }
                catch (Exception ex) { sink.Report($"— logcat stopped: {ex.Message}"); }
            }, token);
        }
        catch (OperationCanceledException) { /* stopping is not a failure */ }
        finally
        {
            IsLogging = false;
        }
    }

    [RelayCommand]
    private void StopLogcat()
    {
        _logcat?.Cancel();
        _logcat = null;
        IsLogging = false;
    }

    [RelayCommand]
    private async Task ClearLogAsync()
    {
        _log.Clear();
        _visible.Clear();
        LogReset?.Invoke();

        // Also clear the device's own buffer, or a restart replays everything just cleared.
        try { await AppServices.RunAsync(() => _services.Adb.ClearLogcat(_serial)); }
        catch (Exception ex) { Message = $"Cleared the view, but not the device's buffer: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task LoadPropertiesAsync()
    {
        try
        {
            var properties = await AppServices.RunAsync(() => _services.Adb.DeviceProperties(_serial));
            DeviceProperties.Clear();
            foreach (var (name, value) in properties)
                DeviceProperties.Add(new DevicePropertyViewModel(name, value));
        }
        catch (Exception ex)
        {
            Message = $"Couldn't read the device properties: {ex.Message}";
        }
    }

    /// <summary>
    /// Feed one raw logcat line through the same path the live stream uses — parse, cap, filter. Public so
    /// the headless renderer can pose a log without a real device.
    /// </summary>
    public void Ingest(string rawLine) => Append(LogcatLine.Parse(rawLine), _services.Settings.Get().LogcatBufferLines);

    /// <summary>
    /// Add a line to the history and, if it passes the filters, to the view. The history is capped so a
    /// chatty device can't grow the process without limit; the same trim falls off the visible view.
    /// </summary>
    void Append(LogcatLine line, int cap)
    {
        _log.Add(line);
        if (_log.Count > cap)
        {
            var excess = _log.Count - cap;
            _log.RemoveRange(0, excess);
            _visible.RemoveRange(0, Math.Min(excess, _visible.Count));
        }

        if (line.Matches(LogLevel, LogSearch))
            _visible.Add(new LogLineViewModel(line));

        LogAppended?.Invoke();
    }

    /// <summary>Scroll the log to its newest line — the view does the scrolling; this just asks.</summary>
    [RelayCommand]
    private void JumpToBottom() => ScrollToEndRequested?.Invoke();

    partial void OnLogSearchChanged(string value) => ReapplyLogFilter();
    partial void OnLogLevelChanged(LogLevel value) => ReapplyLogFilter();

    /// <summary>Re-derive the visible log from the full history, so loosening a filter brings lines back.</summary>
    void ReapplyLogFilter()
    {
        _visible.Clear();
        foreach (var line in _log)
            if (line.Matches(LogLevel, LogSearch)) _visible.Add(new LogLineViewModel(line));
        LogReset?.Invoke();
    }

    /// <summary>Stop the stream. Called by the window when it closes.</summary>
    public void Close() => StopLogcat();
}
