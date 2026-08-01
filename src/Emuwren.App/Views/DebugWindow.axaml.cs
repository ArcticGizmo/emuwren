using System;
using Avalonia.Controls;
using Avalonia.Input;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

/// <summary>
/// A per-device debug window — live logcat and device properties. Non-blocking on purpose (shown with
/// <c>Show</c>, not <c>ShowDialog</c>): the user can leave it open and carry on in the main window, including
/// starting other emulators. It stops its own stream when it closes.
/// </summary>
public partial class DebugWindow : Window
{
    public DebugWindow() => InitializeComponent();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is DebugViewModel vm) vm.Close();
        base.OnClosed(e);
    }
}
