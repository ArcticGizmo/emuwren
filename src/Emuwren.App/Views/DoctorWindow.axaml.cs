using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

/// <summary>
/// Shows a <see cref="DoctorViewModel"/>'s report. Non-modal, so it can sit beside Home while a step is
/// fixed and then be re-run. The window supplies the clipboard, which the view-model can't reach.
/// </summary>
public partial class DoctorWindow : Window
{
    public DoctorWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is DoctorViewModel vm)
            vm.CopyToClipboard = async text =>
            {
                if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            };
    }

    void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
