using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

/// <summary>
/// A per-device debug window — live logcat (a read-only multiline <see cref="TextBox"/>) and device
/// properties. Non-blocking on purpose (shown with <c>Show</c>, not <c>ShowDialog</c>): the user can leave it
/// open and carry on in the main window. It stops its own stream when it closes.
///
/// The log text is rebuilt from the view-model on a throttle rather than per line, and it follows the newest
/// line only while the user is at the bottom with nothing selected — so a live stream never yanks the view
/// down or wipes a selection while they're reading or copying history.
/// </summary>
public partial class DebugWindow : Window
{
    DebugViewModel? _vm;
    ScrollViewer? _scroller;
    readonly DispatcherTimer _refresh;
    bool _dirty;

    public DebugWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, OnRefreshTick);
        _refresh.Start();
    }

    void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.LogAppended -= OnLogAppended;
            _vm.LogReset -= RebuildNow;
            _vm.ScrollToEndRequested -= JumpToEnd;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = DataContext as DebugViewModel;
        if (_vm is null)
            return;

        _vm.LogAppended += OnLogAppended;
        _vm.LogReset += RebuildNow;
        _vm.ScrollToEndRequested += JumpToEnd;
        _vm.PropertyChanged += OnVmPropertyChanged;

        ApplyWrap();
        RebuildNow();
    }

    void OnLogAppended() => _dirty = true;

    void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DebugViewModel.WordWrap)) ApplyWrap();
    }

    void ApplyWrap() => LogBox.TextWrapping = _vm is { WordWrap: true } ? TextWrapping.Wrap : TextWrapping.NoWrap;

    // The throttle: refresh the text at most ~7×/s, and only when following — i.e. at the bottom with no
    // active selection. Otherwise hold, so reading or copying history isn't disturbed by the live tail.
    void OnRefreshTick(object? sender, EventArgs e)
    {
        if (!_dirty || _vm is null) return;
        if (LogBox.SelectionStart != LogBox.SelectionEnd) return;
        if (Scroller() is { } sv && !IsAtBottom(sv)) return;
        _dirty = false;
        Rebuild();
        ScrollToEnd();
    }

    // A wholesale change (filter, clear) or the initial fill — rebuild now regardless of selection/scroll.
    void RebuildNow()
    {
        _dirty = false;
        Rebuild();
        ScrollToEnd();
    }

    // The "↓ Bottom" button: always jump to and follow the tail.
    void JumpToEnd()
    {
        _dirty = false;
        Rebuild();
        ScrollToEnd();
    }

    void Rebuild()
    {
        if (_vm is not null)
            LogBox.Text = string.Join("\n", _vm.VisibleLines.Select(l => l.Display));
    }

    void ScrollToEnd()
    {
        // After the text change lays out, pin to the bottom.
        Dispatcher.UIThread.Post(() =>
        {
            if (Scroller() is { } sv)
                sv.Offset = new Vector(sv.Offset.X, sv.Extent.Height);
        }, DispatcherPriority.Background);
    }

    ScrollViewer? Scroller() => _scroller ??= LogBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    static bool IsAtBottom(ScrollViewer sv) =>
        sv.Extent.Height <= sv.Viewport.Height + 1
        || sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 24;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _refresh.Stop();
        if (DataContext is DebugViewModel vm) vm.Close();
        base.OnClosed(e);
    }
}
