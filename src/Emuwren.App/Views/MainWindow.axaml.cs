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
                vm.OperationStarted += ShowOperation;
        };
    }

    void ShowOperation(OperationProgressViewModel operation)
        => new OperationProgressWindow { DataContext = operation }.Show(this);
}
