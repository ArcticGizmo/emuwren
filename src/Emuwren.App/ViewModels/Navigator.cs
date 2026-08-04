using System;

namespace Emuwren.App.ViewModels;

/// <summary>
/// App-level navigation between the top-level pages, plus "go there and start the action" shortcuts so
/// an empty state can be a one-click fix (e.g. Emulators with no AVDs → jump to SDK to grab a system
/// image). Wired up by <see cref="MainWindowViewModel"/> once every page exists.
/// </summary>
public sealed class Navigator
{
    Action<PageViewModel> _navigate = static _ => { };
    PageViewModel? _home;
    PageViewModel? _sdk;
    PageViewModel? _emulators;
    PageViewModel? _projects;
    PageViewModel? _settings;

    public void Configure(Action<PageViewModel> navigate, PageViewModel home,
        PageViewModel sdk, PageViewModel emulators, PageViewModel projects, PageViewModel settings)
    {
        _navigate = navigate;
        _home = home;
        _sdk = sdk;
        _emulators = emulators;
        _projects = projects;
        _settings = settings;
    }

    public void GoHome() => Go(_home);
    public void GoToSdk() => Go(_sdk);
    public void GoToEmulators() => Go(_emulators);
    public void GoToProjects() => Go(_projects);
    public void GoToSettings() => Go(_settings);

    void Go(PageViewModel? page)
    {
        if (page is not null) _navigate(page);
    }
}
