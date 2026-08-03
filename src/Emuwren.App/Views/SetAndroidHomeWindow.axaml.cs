using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

/// <summary>
/// The ANDROID_HOME editor, shown as a modal dialog. It shares the <see cref="HomeViewModel"/> with the
/// page, so the input, scope toggle and Save/Cancel commands are the same ones — the window only owns its
/// own lifetime: it closes when <see cref="HomeViewModel.IsEditingAndroidHome"/> drops to false (Cancel, or
/// once Save commits), and a close from the window chrome or Escape is folded back into Cancel so the flag
/// never lingers.
///
/// It also owns the folder picker while it's open, so Browse… parents to this dialog rather than the
/// main window (which is disabled underneath a modal).
/// </summary>
public partial class SetAndroidHomeWindow : Window
{
    HomeViewModel? _vm;

    public SetAndroidHomeWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelChanged;
            _vm.PickFolder = null;
        }
        _vm = DataContext as HomeViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelChanged;
            _vm.PickFolder = PickFolderAsync;
        }
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Cancel and a committed Save both drop IsEditingAndroidHome; either way the dialog's job is done.
        if (e.PropertyName == nameof(HomeViewModel.IsEditingAndroidHome) && _vm is { IsEditingAndroidHome: false })
            Close();
    }

    async Task<string?> PickFolderAsync()
    {
        if (StorageProvider is not { } storage) return null;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your Android SDK folder",
            AllowMultiple = false,
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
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
            _vm.PickFolder = null;
            // Closed from the window chrome or Escape while the form was still open — treat it as Cancel so
            // the page doesn't think an edit is still in flight.
            if (_vm.IsEditingAndroidHome) _vm.CancelEditAndroidHomeCommand.Execute(null);
        }
        base.OnClosed(e);
    }
}
