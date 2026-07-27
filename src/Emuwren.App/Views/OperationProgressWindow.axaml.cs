using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Emuwren.App.Views;

/// <summary>
/// The live checklist for a long operation (an SDK install, a CLI install). Non-blocking on purpose —
/// the user can leave it open and keep using the app while it runs.
/// </summary>
public partial class OperationProgressWindow : Window
{
    public OperationProgressWindow() => InitializeComponent();

    void OnClose(object? sender, RoutedEventArgs e) => Close();
}
