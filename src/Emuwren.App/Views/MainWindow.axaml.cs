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
                vm.SetAndroidHomeRequested += ShowSetAndroidHome;
                vm.ConfirmPathChangeRequested += ShowConfirmPathChange;
                vm.RecommendSystemImageRequested += ShowRecommendSystemImage;
                vm.DebugRequested += ShowDebug;
                vm.DoctorRequested += ShowDoctor;
            }
        };
    }

    // Non-blocking, so the report can stay open beside Home while a step is fixed, then be re-run.
    void ShowDoctor(DoctorViewModel doctor)
        => new DoctorWindow { DataContext = doctor }.Show(this);

    void ShowOperation(OperationProgressViewModel operation)
        => new OperationProgressWindow { DataContext = operation }.Show(this);

    // The new-device form is a true modal — it's a focused, one-off task, and blocking the shell while it's
    // up keeps the AVD list from shifting underneath it.
    async void ShowCreateAvd(EmulatorsViewModel emulators)
        => await new CreateAvdWindow { DataContext = emulators }.ShowDialog(this);

    // Setting ANDROID_HOME is a focused, one-off machine-environment edit — a modal keeps it in front of the
    // user instead of unfolding below the checks where it was easy to miss.
    async void ShowSetAndroidHome(HomeViewModel home)
        => await new SetAndroidHomeWindow { DataContext = home }.ShowDialog(this);

    // A PATH change shows its full before/after for confirmation — same reasoning as ANDROID_HOME, so it
    // gets the same modal treatment rather than unfolding below the checks.
    async void ShowConfirmPathChange(HomeViewModel home)
        => await new ConfirmPathChangeWindow { DataContext = home }.ShowDialog(this);

    // The system-image picker is a focused, one-off choice — a modal keeps it in front of the user, and
    // blocking the shell while it's up keeps the steps from shifting underneath it.
    async void ShowRecommendSystemImage(HomeViewModel home)
        => await new RecommendSystemImageWindow { DataContext = home }.ShowDialog(this);

    // The debug view is non-blocking on purpose: it streams one device's log while the main window stays
    // usable for starting others.
    void ShowDebug(DebugViewModel debug)
        => new DebugWindow { DataContext = debug }.Show(this);
}
