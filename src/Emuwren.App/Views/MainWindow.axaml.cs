using Avalonia.Controls;
using Emuwren.App.ViewModels;

namespace Emuwren.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // A page that starts a long operation gets its checklist in its own non-blocking window, so
        // the user can leave it open and carry on elsewhere in the app.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.OperationStarted += ShowOperation;
                vm.CreateAvdRequested += ShowCreateAvd;
            }
        };
    }

    void ShowOperation(OperationProgressViewModel operation)
        => new OperationProgressWindow { DataContext = operation }.Show(this);

    // The new-device form is a true modal — it's a focused, one-off task, and blocking the shell while it's
    // up keeps the AVD list from shifting underneath it.
    async void ShowCreateAvd(EmulatorsViewModel emulators)
        => await new CreateAvdWindow { DataContext = emulators }.ShowDialog(this);
}
