using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Emulator;
using Emuwren.Core.Projects;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The Projects section: the <c>emuwren.json</c> files Emuwren remembers, each a named set of emulators. You
/// create a project, copy devices into it (M3), and export it; a teammate imports it (M4). The files are the
/// projects — this page only remembers where they are (their paths, in the settings store).
/// </summary>
public partial class ProjectsViewModel : PageViewModel
{
    readonly AppServices _services;
    readonly Navigator _nav;

    public override string Title => "Projects";

    /// <summary>
    /// Picks where to save a new project file, given a suggested name, or null if cancelled. Set by the view.
    /// </summary>
    public Func<string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Picks an existing project file to open, or null if cancelled. Set by the view.</summary>
    public Func<Task<string?>>? PickOpenFile { get; set; }

    public ObservableCollection<ProjectItemViewModel> Projects { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ProjectItemViewModel? _selected;

    public bool HasSelection => Selected is not null;

    public bool HasProjects => Projects.Count > 0;

    // --- New-project inline form ---

    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private string _newName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private bool _messageIsError;

    public bool HasMessage => Message.Length > 0;

    public ProjectsViewModel(AppServices services, Navigator nav)
    {
        _services = services;
        _nav = nav;
    }

    protected override void OnActivated() => Reload();

    /// <summary>Re-read every known project file off disk, keeping the current selection by path.</summary>
    void Reload()
    {
        var previous = Selected?.Path;

        Projects.Clear();
        foreach (var path in _services.Settings.Get().KnownProjects)
            Projects.Add(ProjectItemViewModel.Load(path));

        OnPropertyChanged(nameof(HasProjects));
        NavCount = Projects.Count;

        Selected = previous is not null
            ? Projects.FirstOrDefault(p => PathEquals(p.Path, previous)) ?? Projects.FirstOrDefault()
            : Projects.FirstOrDefault();
    }

    // --- New ---

    [RelayCommand]
    private void BeginCreate()
    {
        Message = "";
        NewName = "";
        IsCreating = true;
    }

    [RelayCommand]
    private void CancelCreate() => IsCreating = false;

    [RelayCommand]
    private async Task CreateAsync()
    {
        var name = NewName.Trim();
        try
        {
            ProjectNames.ValidateProjectName(name);
        }
        catch (ArgumentException ex)
        {
            Fail(ex.Message); // the form stays open beside the field it's about
            return;
        }

        if (PickSaveFile is null) { Fail("Saving isn't available here."); return; }
        var path = await PickSaveFile("emuwren.json");
        if (path is null) return; // cancelled the picker

        try
        {
            await AppServices.RunAsync(() => ProjectStore.Write(path, Project.Empty(name)));
            IsCreating = false;
            Remember(path);
            Reload();
            Select(path);
            Note($"Created project “{name}”.");
        }
        catch (Exception ex)
        {
            Fail($"Couldn't create the project: {ex.Message}");
        }
    }

    // --- Open ---

    [RelayCommand]
    private async Task OpenAsync()
    {
        Message = "";
        if (PickOpenFile is null) { Fail("Opening isn't available here."); return; }
        var path = await PickOpenFile();
        if (path is null) return;

        var project = await AppServices.RunAsync(() => ProjectStore.Read(path));
        if (project is null)
        {
            Fail($"{System.IO.Path.GetFileName(path)} isn't an Emuwren project file.");
            return;
        }

        Remember(path);
        Reload();
        Select(path);
        Note($"Opened project “{project.Name}”.");
    }

    // --- Export ---

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Selected is not { Project: { } project, Path: var path })
        {
            Fail("Select a healthy project to export.");
            return;
        }

        try
        {
            await AppServices.RunAsync(() => ProjectStore.Write(path, project));
            Note($"Exported “{project.Name}” to {System.IO.Path.GetFileName(path)}.");
        }
        catch (Exception ex)
        {
            Fail($"Couldn't export the project: {ex.Message}");
        }
    }

    // --- Forget (removes from the list, never deletes the file) ---

    [RelayCommand]
    private void Forget(ProjectItemViewModel? item)
    {
        if (item is null) return;
        var settings = _services.Settings.Get();
        settings.KnownProjects = settings.KnownProjects.Where(p => !PathEquals(p, item.Path)).ToList();
        _services.Settings.Save(settings);
        Reload();
        Note($"Removed “{item.Name}” from the list. The file on disk is untouched.");
    }

    [RelayCommand]
    private void GoToEmulators() => _nav.GoToEmulators();

    // --- Copy devices into the project ---
    //
    // The M3 authoring flow: pick devices you already have and copy them in. Each becomes a fresh
    // <project>_<name> AVD (see ProjectMaterializer) — your originals are untouched — and its recipe is added
    // to the project file. Pure disk read + write; no adb, nothing that could start a server.

    [ObservableProperty] private bool _isCopying;
    [ObservableProperty] private bool _isBusy;

    /// <summary>The devices on disk you can copy in — checked ones get copied.</summary>
    public ObservableCollection<AvailableAvdViewModel> AvailableAvds { get; } = [];

    public bool HasAvailableAvds => AvailableAvds.Count > 0;

    [RelayCommand]
    private void BeginCopyIn()
    {
        if (Selected is not { IsHealthy: true }) return;
        Message = "";

        AvailableAvds.Clear();
        // Read the AVDs straight off disk — copying needs their definitions, not their running state, so
        // this never touches adb.
        foreach (var avd in _services.Emulators.Store.List())
            AvailableAvds.Add(new AvailableAvdViewModel(avd));
        OnPropertyChanged(nameof(HasAvailableAvds));

        IsCopying = true;
    }

    [RelayCommand]
    private void CancelCopyIn() => IsCopying = false;

    [RelayCommand]
    private async Task ConfirmCopyInAsync()
    {
        if (Selected is not { Project: { } project, Path: var path }) return;

        var chosen = AvailableAvds.Where(a => a.IsChecked).Select(a => a.Avd).ToList();
        if (chosen.Count == 0) { Fail("Pick at least one device to copy in."); return; }

        IsBusy = true;
        try
        {
            var materializer = new ProjectMaterializer(_services.Emulators.Store);
            var updated = project;
            var created = 0;
            var failures = new List<string>();

            foreach (var avd in chosen)
            {
                var entry = ProjectBuilder.FromAvd(avd, project.Name);
                var withEntry = updated.WithEmulator(entry);
                try
                {
                    // Create the prefixed AVD first; only record the entry if that succeeded.
                    await AppServices.RunAsync(() => materializer.Create(withEntry, entry));
                    updated = withEntry;
                    created++;
                }
                catch (Exception ex)
                {
                    failures.Add($"{avd.Name} — {ex.Message}");
                }
            }

            if (created > 0)
                await AppServices.RunAsync(() => ProjectStore.Write(path, updated));

            IsCopying = false;
            Reload();
            Select(path);

            if (failures.Count == 0)
                Note($"Copied {Devices(created)} into “{project.Name}”.");
            else if (created > 0)
                Fail($"Copied {Devices(created)}; {failures.Count} skipped — {string.Join("; ", failures)}");
            else
                Fail($"Nothing copied — {string.Join("; ", failures)}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    static string Devices(int n) => n == 1 ? "1 device" : $"{n} devices";

    // --- Plumbing ---

    /// <summary>Add a path to the remembered list, normalised and de-duplicated.</summary>
    void Remember(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        var settings = _services.Settings.Get();
        if (settings.KnownProjects.Any(p => PathEquals(p, full))) return;
        settings.KnownProjects = [.. settings.KnownProjects, full];
        _services.Settings.Save(settings);
    }

    void Select(string path) => Selected = Projects.FirstOrDefault(p => PathEquals(p.Path, path)) ?? Selected;

    static bool PathEquals(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b),
            StringComparison.OrdinalIgnoreCase);

    void Note(string message) { Message = message; MessageIsError = false; }
    void Fail(string message) { Message = message; MessageIsError = true; }
}

/// <summary>
/// One remembered project in the list: the file's path and what reading it produced — a loaded
/// <see cref="Project"/>, or an error if the file is gone or unreadable.
/// </summary>
public sealed partial class ProjectItemViewModel : ObservableObject
{
    ProjectItemViewModel(string path, Project? project, string? error)
    {
        Path = path;
        Project = project;
        Error = error;
        foreach (var e in project?.Emulators ?? [])
            Emulators.Add(new ProjectEmulatorRowViewModel(e, project!.PhysicalName(e)));
    }

    /// <summary>Read the file at <paramref name="path"/> into an item, capturing any failure as text.</summary>
    public static ProjectItemViewModel Load(string path)
    {
        if (!System.IO.File.Exists(path))
            return new ProjectItemViewModel(path, null, "File not found — it may have moved or been deleted.");

        var project = ProjectStore.Read(path);
        return project is null
            ? new ProjectItemViewModel(path, null, "Not a readable Emuwren project file.")
            : new ProjectItemViewModel(path, project, null);
    }

    public string Path { get; }
    public Project? Project { get; }
    public string? Error { get; }

    public bool IsHealthy => Project is not null;

    public string Name => Project?.Name ?? System.IO.Path.GetFileNameWithoutExtension(Path);

    public ObservableCollection<ProjectEmulatorRowViewModel> Emulators { get; } = [];

    /// <summary>"3 emulators" / "1 emulator" / "empty" — or the error, when unhealthy.</summary>
    public string Subtitle => Error ?? (Emulators.Count switch
    {
        0 => "No emulators yet",
        1 => "1 emulator",
        var n => $"{n} emulators",
    });

    public string PathDisplay => Path;

    public bool IsEmpty => IsHealthy && Emulators.Count == 0;
}

/// <summary>One emulator row within a project's detail: its logical name, the AVD it becomes, and a summary.</summary>
public sealed class ProjectEmulatorRowViewModel(ProjectEmulator emulator, string physicalName)
{
    public string DisplayName => emulator.DisplayName;
    public string Logical => emulator.Name;
    public string Physical => physicalName;

    /// <summary>"API 34 · x86_64 · google_apis_playstore" from what the entry recorded.</summary>
    public string Summary => string.Join(" · ", new[]
    {
        emulator.Api is { Length: > 0 } api ? "API " + api : null,
        emulator.Abi,
        Variant(emulator.SystemImage),
    }.Where(s => s is { Length: > 0 }));

    public string Packages => emulator.Packages.Count == 1 ? "1 package" : $"{emulator.Packages.Count} packages";

    static string? Variant(string? systemImage)
    {
        if (systemImage is not { Length: > 0 }) return null;
        var parts = systemImage.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[^2] : null;
    }
}

/// <summary>A device on disk offered in the "copy in" picker, with a checkbox.</summary>
public sealed partial class AvailableAvdViewModel(AvdInfo avd) : ObservableObject
{
    public AvdInfo Avd { get; } = avd;

    public string Name => Avd.Name;
    public string DisplayName => Avd.DisplayName;
    public string Summary => Avd.Summary;

    [ObservableProperty] private bool _isChecked;
}
