using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

/// <summary>
/// The "add a system image" picker, shown as a modal dialog. It shares the <see cref="HomeViewModel"/> with
/// the page — the API-level choice, the package preview and the Install/Cancel commands are the same ones —
/// and owns only its own lifetime: it closes when <see cref="HomeViewModel.IsChoosingImage"/> drops to false
/// (Cancel, or once Install commits and hands off to the progress window). A close from the window chrome or
/// Escape is folded back into Cancel so the flag never lingers. Mirrors <see cref="SetAndroidHomeWindow"/>.
/// </summary>
public partial class RecommendSystemImageWindow : Window
{
    HomeViewModel? _vm;

    public RecommendSystemImageWindow()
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
        // Cancel and a committed Install both drop IsChoosingImage; either way the dialog's job is done.
        if (e.PropertyName == nameof(HomeViewModel.IsChoosingImage) && _vm is { IsChoosingImage: false })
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
            // Closed from the window chrome or Escape while the picker was still open — treat it as Cancel so
            // the page doesn't think a choice is still in flight.
            if (_vm.IsChoosingImage) _vm.CancelChooseImageCommand.Execute(null);
        }
        base.OnClosed(e);
    }
}
