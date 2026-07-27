using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();

        // The view-model asks for a folder without knowing what a window is; supply the picker here.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel vm) vm.PickFolder = PickFolderAsync;
        };
    }

    async Task<string?> PickFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select an Android SDK folder",
            AllowMultiple = false,
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
