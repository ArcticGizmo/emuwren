using Avalonia.Controls;

namespace Emuwren.App.Views;

public partial class HomeView : UserControl
{
    // The ANDROID_HOME folder picker lives with the editor's modal dialog (SetAndroidHomeWindow), which
    // owns HomeViewModel.PickFolder while it's open — so there's nothing to wire here.
    public HomeView() => InitializeComponent();
}
