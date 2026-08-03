using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

/// <summary>
/// The PATH-change confirmation, shown as a modal dialog. It shares the <see cref="HomeViewModel"/> with the
/// page, so the before/after and Apply/Cancel commands are the same ones — the window only owns its own
/// lifetime: it closes when <see cref="HomeViewModel.IsConfirmingPathChange"/> drops to false (Cancel, or
/// once Apply commits), and a close from the window chrome or Escape is folded back into Cancel so the flag
/// never lingers.
/// </summary>
public partial class ConfirmPathChangeWindow : Window
{
    HomeViewModel? _vm;

    public ConfirmPathChangeWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as HomeViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Cancel and a committed Apply both drop IsConfirmingPathChange; either way the dialog's job is done.
        if (e.PropertyName == nameof(HomeViewModel.IsConfirmingPathChange) && _vm is { IsConfirmingPathChange: false })
            Close();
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
            // Closed from the window chrome or Escape while the confirmation was still up — treat it as
            // Cancel so the page doesn't think a change is still pending.
            if (_vm.IsConfirmingPathChange) _vm.CancelPathChangeCommand.Execute(null);
        }
        base.OnClosed(e);
    }
}
