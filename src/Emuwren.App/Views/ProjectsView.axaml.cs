using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

public partial class ProjectsView : UserControl
{
    public ProjectsView()
    {
        InitializeComponent();

        // The view-model asks for save/open paths without knowing what a window is; supply the pickers here.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ProjectsViewModel vm)
            {
                vm.PickSaveFile = PickSaveFileAsync;
                vm.PickOpenFile = PickOpenFileAsync;
            }
        };
    }

    static readonly FilePickerFileType[] ProjectTypes =
    [
        new FilePickerFileType("Emuwren project") { Patterns = ["emuwren.json", "*.emuwren.json"] },
        new FilePickerFileType("JSON") { Patterns = ["*.json"] },
    ];

    async Task<string?> PickSaveFileAsync(string suggestedName)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save project file",
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices = ProjectTypes,
        });

        return file?.TryGetLocalPath();
    }

    async Task<string?> PickOpenFileAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a project file",
            AllowMultiple = false,
            FileTypeFilter = ProjectTypes,
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
