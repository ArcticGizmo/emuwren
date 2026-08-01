using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

/// <summary>
/// The new-device form, shown as a modal dialog. It shares the <see cref="EmulatorsViewModel"/> with the
/// page, so the form fields and commands are the same ones — the window only owns its own lifetime:
/// it closes when <see cref="EmulatorsViewModel.IsCreating"/> drops to false (Cancel, or once Create
/// commits and hands off to the progress window), and a close from the window chrome or Escape is folded
/// back into Cancel so the flag never lingers.
/// </summary>
public partial class CreateAvdWindow : Window
{
    EmulatorsViewModel? _vm;

    public CreateAvdWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as EmulatorsViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Cancel and a committed Create both drop IsCreating; either way the dialog's job is done.
        if (e.PropertyName == nameof(EmulatorsViewModel.IsCreating) && _vm is { IsCreating: false })
            Close();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Feed the preview the monitor this window landed on, so it can draw the device against it. The
        // screen's logical size (physical pixels ÷ scaling ÷ 96 dpi) is Windows' own notion of how big the
        // monitor is — approximate, but a familiar yardstick, which is all the preview is after.
        var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        if (_vm is null || screen is null) return;

        var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        _vm.SetMonitor(
            screen.Bounds.Width / scaling / 96.0,
            screen.Bounds.Height / scaling / 96.0);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelChanged;
            // Closed from the window chrome or Escape while the form was still open — treat it as Cancel so
            // the page doesn't think a create is still in flight.
            if (_vm.IsCreating) _vm.CancelCreateCommand.Execute(null);
        }
        base.OnClosed(e);
    }
}
