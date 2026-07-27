namespace Emuwren.App.ViewModels;

/// <summary>
/// The SDK package manager: the CLI's catalogue grouped by category and API level, searchable and
/// filterable, with install / remove / update driven through the progress checklist.
/// </summary>
/// <remarks>Populated in M3; a shell for now.</remarks>
public partial class SdkViewModel(AppServices services, Navigator nav) : PageViewModel
{
    readonly AppServices _services = services;
    readonly Navigator _nav = nav;

    public override string Title => "SDK";
}
