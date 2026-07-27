namespace Emuwren.App.ViewModels;

/// <summary>
/// The emulator section: the AVD list with a detail pane split into Configure (hardware, via
/// <c>config.ini</c>), Run (start / cold boot / stop / wipe / screenshot), and Debug (logcat and
/// device properties, via adb).
/// </summary>
/// <remarks>Populated in M4; a shell for now.</remarks>
public partial class EmulatorsViewModel(AppServices services, Navigator nav) : PageViewModel
{
    readonly AppServices _services = services;
    readonly Navigator _nav = nav;

    public override string Title => "Emulators";
}
