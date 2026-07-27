namespace Emuwren.App.ViewModels;

/// <summary>
/// The front door: a status dashboard over the machine's Android setup — is the CLI installed, is
/// <c>ANDROID_HOME</c> set and pointing at a real SDK, is <c>platform-tools</c> on the user PATH — with a
/// one-click fix beside each failing check.
/// </summary>
/// <remarks>Populated in M1 (CLI detection/install) and M2 (environment); a shell for now.</remarks>
public partial class HomeViewModel(AppServices services, Navigator nav) : PageViewModel
{
    readonly AppServices _services = services;
    readonly Navigator _nav = nav;

    public override string Title => "Home";
}
