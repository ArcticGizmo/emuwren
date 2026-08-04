using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Emulator;
using Emuwren.Core.Operations;
using Emuwren.Core.Projects;
using Emuwren.Core.Sdk;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The Projects section: the <c>emuwren.json</c> files Emuwren remembers, each a named set of emulators. You
/// create a project, copy devices into it (M3), export it, and import one (M4) — which reconciles it against
/// the machine, installing missing packages and creating missing devices. The files are the projects — this
/// page only remembers where they are (their paths, in the settings store).
/// </summary>
public partial class ProjectsViewModel : PageViewModel, IOperationHost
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
    [NotifyPropertyChangedFor(nameof(ShowSelectPrompt))]
    private ProjectItemViewModel? _selected;

    public bool HasSelection => Selected is not null;

    public bool HasProjects => Projects.Count > 0;

    /// <summary>Show the "pick a project" hint only when there are projects but none is selected — otherwise
    /// it would sit in the same panel behind the selected project's detail.</summary>
    public bool ShowSelectPrompt => HasProjects && !HasSelection;

    /// <summary>Any open inline panel (define / copy-in / import preview) belongs to the project it was
    /// opened on — close them all when the selection changes so none lingers over a different project.</summary>
    partial void OnSelectedChanged(ProjectItemViewModel? value)
    {
        IsDefining = false;
        DefineIsEdit = false;
        _editingOriginal = null;
        IsCopying = false;
        IsImporting = false;
        ImportPreview = null;
        _pendingImport = null;
    }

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
        OnPropertyChanged(nameof(ShowSelectPrompt));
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
            {
                await AppServices.RunAsync(() => ProjectStore.Write(path, updated));
                // New AVDs on disk — refresh the Emulators list without a manual Refresh.
                _services.NotifyStateChanged();
            }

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

    // --- Define / edit an emulator (no AVD, no download) ---
    //
    // Author a device — a form factor plus a system image spec — for an API you may not have installed, or
    // edit one already in the project. Either way it writes a recipe into the project file only; import
    // creates and downloads it later. The same form serves both (see DefineIsEdit).

    /// <summary>The curated form factors, shared with the create-AVD form.</summary>
    public IReadOnlyList<DeviceProfile> DeviceProfilesList { get; } = DeviceProfiles.All;

    /// <summary>The image flavours offered when defining — the ones Emuwren has a display name for.</summary>
    public IReadOnlyList<string> Variants { get; } =
        ["google_apis_playstore", "google_apis", "default", "android-tv", "android-wear", "android-automotive"];

    public IReadOnlyList<string> Abis { get; } = ["x86_64", "arm64-v8a", "x86", "armeabi-v7a"];

    /// <summary>The API levels offered, sourced from the last SDK listing so unfetched ones aren't offered.</summary>
    public ObservableCollection<string> ApiLevels { get; } = [];

    static readonly string[] FallbackApiLevels =
        ["36", "35", "34", "33", "32", "31", "30", "29", "28", "27", "26", "25", "24"];

    [ObservableProperty] private bool _isDefining;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DefineHeading))]
    [NotifyPropertyChangedFor(nameof(DefineButtonLabel))]
    private bool _defineIsEdit;

    public string DefineHeading => DefineIsEdit ? "Edit emulator" : "Define an emulator";
    public string DefineButtonLabel => DefineIsEdit ? "Save changes" : "Add to project";

    [ObservableProperty] private DeviceProfile? _defineDevice;
    [ObservableProperty] private string _defineApi = "";
    [ObservableProperty] private string _defineVariant = "google_apis_playstore";
    [ObservableProperty] private string _defineAbi = "x86_64";
    [ObservableProperty] private string _defineName = "";
    [ObservableProperty] private string _defineDisplayName = "";
    [ObservableProperty] private string _defineRamText = "";
    [ObservableProperty] private string _defineHeapText = "";
    [ObservableProperty] private string _defineCoresText = "";

    /// <summary>The emulator being edited, or null when defining a new one.</summary>
    ProjectEmulator? _editingOriginal;

    /// <summary>The last auto-suggested name, so a name the user typed themselves isn't overwritten.</summary>
    string _lastSuggestedName = "";

    [RelayCommand]
    private void BeginDefine()
    {
        if (Selected is not { IsHealthy: true }) return;
        Message = "";
        try
        {
            _editingOriginal = null;
            DefineIsEdit = false;
            LoadApiLevels();

            DefineDevice ??= DeviceProfiles.ById("medium_phone") ?? DeviceProfiles.All[0];
            if (DefineApi.Length == 0 || !ApiLevels.Contains(DefineApi))
                // Default to the newest numeric level rather than a codename (CANARY sorts first but is
                // rarely what you want for a new device).
                DefineApi = ApiLevels.FirstOrDefault(a => a.All(char.IsDigit))
                            ?? ApiLevels.FirstOrDefault() ?? "34";
            DefineVariant = "google_apis_playstore";
            DefineAbi = "x86_64";
            DefineDisplayName = "";
            ApplyDeviceDefaults(DefineDevice);
            DefineName = SuggestDefineName();
            IsDefining = true;
        }
        catch (Exception ex)
        {
            IsDefining = false;
            Fail($"Couldn't open the define form: {ex.Message}");
        }
    }

    [RelayCommand]
    private void BeginEdit(ProjectEmulatorRowViewModel? row)
    {
        if (row is null || Selected is not { IsHealthy: true }) return;
        Message = "";
        try
        {
            LoadApiLevels();

            var e = row.Emulator;
            _editingOriginal = e;
            DefineIsEdit = true; // set first, so setting the device below doesn't reset the fields

            var image = SystemImage.FromPath(e.SystemImage);
            DefineDevice = DeviceProfiles.ById(e.Device) ?? DeviceProfiles.ById("medium_phone") ?? DeviceProfiles.All[0];
            DefineApi = e.Api ?? image?.ApiLabel ?? "";
            if (DefineApi is { Length: > 0 } && !ApiLevels.Contains(DefineApi))
                ApiLevels.Insert(0, DefineApi); // keep the current level selectable even if it isn't listed
            DefineVariant = image?.Variant ?? "google_apis_playstore";
            DefineAbi = e.Abi ?? image?.Abi ?? "x86_64";
            DefineName = e.Name;
            DefineDisplayName = string.Equals(e.DisplayName, e.Name, StringComparison.Ordinal) ? "" : e.DisplayName;
            DefineRamText = Text(e.Hardware.RamMb);
            DefineHeapText = Text(e.Hardware.HeapMb);
            DefineCoresText = Text(e.Hardware.Cores);
            IsDefining = true;
        }
        catch (Exception ex)
        {
            IsDefining = false;
            _editingOriginal = null;
            DefineIsEdit = false;
            Fail($"Couldn't open the edit form: {ex.Message}");
        }
    }

    // While defining (not editing), the device and API drive the resource defaults and the suggested name.
    partial void OnDefineDeviceChanged(DeviceProfile? value)
    {
        if (DefineIsEdit) return;
        ApplyDeviceDefaults(value);
        MaybeResuggestName();
    }

    partial void OnDefineApiChanged(string value)
    {
        if (!DefineIsEdit) MaybeResuggestName();
    }

    void ApplyDeviceDefaults(DeviceProfile? device)
    {
        if (device is null) return;
        DefineRamText = Text(device.RamMb);
        DefineHeapText = Text(device.HeapMb);
        DefineCoresText = Text(device.Cores);
    }

    /// <summary>Re-suggest the name only when the user hasn't typed their own.</summary>
    void MaybeResuggestName()
    {
        if (DefineName.Length == 0 || DefineName == _lastSuggestedName)
            DefineName = SuggestDefineName();
    }

    string SuggestDefineName()
    {
        var device = DefineDevice?.Id ?? "device";
        var api = DefineApi is { Length: > 0 } a ? "_api" + a : "";
        _lastSuggestedName = device + api;
        return _lastSuggestedName;
    }

    /// <summary>
    /// Populate <see cref="ApiLevels"/> from the levels scraped on the last package fetch (newest first) —
    /// "what the SDK manager returns", read from a tiny cache rather than re-derived. A short static list
    /// stands in when nothing's been fetched yet, so defining still works on a machine that hasn't opened
    /// the SDK page.
    /// </summary>
    void LoadApiLevels()
    {
        List<string> levels;
        try { levels = _services.ApiLevels.Read().ToList(); }
        catch { levels = []; }
        if (levels.Count == 0) levels = [.. FallbackApiLevels];

        ApiLevels.Clear();
        foreach (var level in levels) ApiLevels.Add(level);
    }

    [RelayCommand]
    private void CancelDefine()
    {
        IsDefining = false;
        DefineIsEdit = false;
        _editingOriginal = null;
    }

    [RelayCommand]
    private async Task ConfirmDefineAsync()
    {
        if (Selected is not { Project: { } project, Path: var path }) return;
        if (DefineDevice is not { } device) { Fail("Pick a device to base it on."); return; }

        var name = DefineName.Trim();
        if (!ProjectNames.IsValid(name))
        {
            Fail($"“{name}” can't be an emulator name — use only letters, digits, dots, underscores and hyphens.");
            return;
        }

        var api = DefineApi?.Trim() ?? "";
        if (api.Length == 0 || api.Any(char.IsWhiteSpace))
        {
            Fail("Pick an API level — a number like 34, or a codename.");
            return;
        }

        var image = SystemImage.FromPath($"system-images/android-{api}/{DefineVariant}/{DefineAbi}");
        if (image is null)
        {
            Fail("Couldn't form a system image from those parts — check the API level.");
            return;
        }

        AvdHardware hardware;
        try
        {
            hardware = new AvdHardware(
                RamMb: Number(DefineRamText, device.RamMb, "RAM"),
                HeapMb: Number(DefineHeapText, device.HeapMb, "the VM heap"),
                Cores: Number(DefineCoresText, device.Cores, "the core count"),
                ScreenWidth: device.Width,
                ScreenHeight: device.Height,
                Density: device.Density,
                // Editing preserves GPU / cold-boot, which the form doesn't expose; a new one starts on the
                // defaults.
                GpuMode: _editingOriginal?.Hardware.GpuMode ?? "auto",
                ColdBoot: _editingOriginal?.Hardware.ColdBoot ?? false);
            hardware.Validate();
        }
        catch (ArgumentException ex)
        {
            Fail(ex.Message);
            return;
        }

        var isEdit = _editingOriginal is not null;
        var entry = ProjectBuilder.Define(device, image, name, DefineDisplayName.Trim(), hardware);

        var updated = project;
        // A rename in edit mode: drop the old entry before adding the renamed one.
        if (_editingOriginal is { } original && !string.Equals(original.Name, name, StringComparison.OrdinalIgnoreCase))
            updated = updated.WithoutEmulator(original.Name);
        updated = updated.WithEmulator(entry);

        try
        {
            await AppServices.RunAsync(() => ProjectStore.Write(path, updated));
            IsDefining = false;
            DefineIsEdit = false;
            _editingOriginal = null;
            Reload();
            Select(path);
            Note(isEdit
                ? $"Updated “{name}” in “{project.Name}”."
                : $"Added “{name}” to “{project.Name}”. Import to download and create it.");
        }
        catch (Exception ex)
        {
            Fail($"Couldn't save the emulator: {ex.Message}");
        }
    }

    /// <summary>Remove an emulator from the project. Any AVD it created on disk is left alone.</summary>
    [RelayCommand]
    private async Task RemoveEmulatorAsync(ProjectEmulatorRowViewModel? row)
    {
        if (row is null || Selected is not { Project: { } project, Path: var path }) return;

        try
        {
            await AppServices.RunAsync(() => ProjectStore.Write(path, project.WithoutEmulator(row.Logical)));
            Reload();
            Select(path);
            Note($"Removed “{row.Logical}” from “{project.Name}”. Any AVD it created is left alone.");
        }
        catch (Exception ex)
        {
            Fail($"Couldn't remove it: {ex.Message}");
        }
    }

    static string Text(int? value) =>
        value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";

    /// <summary>Parse a resource field: blank falls back to the device default; gibberish is a legible error.</summary>
    static int Number(string text, int fallback, string what)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var value))
            return value;
        throw new ArgumentException($"“{text.Trim()}” isn't a number for {what}.");
    }

    // --- Import (reconcile) ---
    //
    // Make the machine match the project: install the packages it needs, create the devices it defines. An
    // existing device that DIFFERS is reported, never overwritten — the npm-install contract, not rm -rf.
    // Package installs and device creation run behind the shared progress checklist.

    /// <summary>Raised so the shell shows an import's progress checklist in its own window.</summary>
    public event Action<OperationProgressViewModel>? OperationStarted;

    [ObservableProperty] private bool _isImporting;

    /// <summary>The reconcile preview shown before an import runs, or null.</summary>
    [ObservableProperty] private ImportPreviewViewModel? _importPreview;

    (ProjectItemViewModel Item, ReconcilePlan Plan)? _pendingImport;

    [RelayCommand]
    private async Task BeginImportAsync()
    {
        if (Selected is not { Project: { } project, IsHealthy: true } item)
        {
            Fail("Select a project to import.");
            return;
        }

        Message = "";
        // Machine state, read off disk — no adb, no CLI.
        var installed = await AppServices.RunAsync(InstalledPackages);
        var existing = await AppServices.RunAsync(() => _services.Emulators.Store.List());
        var plan = ProjectReconciler.Plan(project, installed, existing);

        _pendingImport = (item, plan);
        ImportPreview = new ImportPreviewViewModel(plan);
        IsImporting = true;
    }

    [RelayCommand]
    private void CancelImport()
    {
        IsImporting = false;
        ImportPreview = null;
        _pendingImport = null;
    }

    [RelayCommand]
    private async Task ConfirmImportAsync()
    {
        if (_pendingImport is not { } pending || pending.Item.Project is not { } project) return;

        var installPaths = pending.Plan.PackagesToInstall;
        var toCreate = pending.Plan.ToCreate;

        // Creating a device is pure disk, but installing packages needs the CLI — which is only there once
        // the SDK is set up. Don't start an import that can't download what it needs.
        if (installPaths.Count > 0 && !_services.PlatformToolsAndEmulatorInstalled)
        {
            Fail("Importing needs to download packages, but the SDK isn't set up yet — finish setup on Home first.");
            return;
        }

        var itemPath = pending.Item.Path;
        IsImporting = false;
        ImportPreview = null;
        _pendingImport = null;

        var modal = new OperationProgressViewModel($"Importing “{project.Name}”");
        var steps = new List<OperationStep>();
        if (installPaths.Count > 0) steps.AddRange(SdkService.PlanInstall(installPaths));
        foreach (var e in toCreate) steps.Add(new OperationStep(CreateStepId(e.PhysicalName), $"Create {e.PhysicalName}"));
        modal.Load(steps);
        OperationStarted?.Invoke(modal);

        IsBusy = true;
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var ok = true;
            var failures = new List<string>();

            if (installPaths.Count > 0)
            {
                var result = await AppServices.RunAsync(() => _services.Sdk.Install(installPaths, progress));
                if (!result.Succeeded) { ok = false; failures.Add(result.Message); }
            }

            var materializer = new ProjectMaterializer(_services.Emulators.Store);
            var created = 0;
            foreach (var e in toCreate)
            {
                var id = CreateStepId(e.PhysicalName);
                modal.Apply(new OperationStepProgress(id, OperationStepState.Running));
                try
                {
                    await AppServices.RunAsync(() => materializer.Create(project, e.Emulator));
                    modal.Apply(new OperationStepProgress(id, OperationStepState.Done));
                    created++;
                }
                catch (Exception ex)
                {
                    ok = false;
                    failures.Add($"{e.PhysicalName} — {ex.Message}");
                    modal.Apply(new OperationStepProgress(id, OperationStepState.Error) { Detail = ex.Message });
                }
            }

            var summary = ok
                ? $"Imported “{project.Name}” — {Devices(created)} ready."
                : $"Imported “{project.Name}” with problems: {string.Join("; ", failures)}";
            modal.Finish(summary, ok ? OperationStepState.Done : OperationStepState.Warning);
            if (ok) Note(summary); else Fail(summary);
        }
        finally
        {
            IsBusy = false;
            // Devices were created and/or packages installed — tell the Emulators list, Home and the nav to
            // re-read, so the new devices show up without the user having to hit Refresh.
            _services.NotifyStateChanged();
            Reload();
            Select(itemPath);
        }
    }

    static string CreateStepId(string physicalName) => "avd:create:" + physicalName;

    /// <summary>
    /// The package paths already present on disk — installed system images, and the platforms under the SDK
    /// root. Enough to answer "does this project's recipe need anything downloaded?" without a network call.
    /// </summary>
    IReadOnlySet<string> InstalledPackages()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var image in _services.Emulators.SystemImages())
            set.Add(image.Path);

        if (_services.Tools.SdkRoot is { Length: > 0 } root)
        {
            var platforms = System.IO.Path.Combine(root, "platforms");
            if (System.IO.Directory.Exists(platforms))
                foreach (var dir in System.IO.Directory.GetDirectories(platforms))
                    set.Add("platforms/" + System.IO.Path.GetFileName(dir));
        }

        return set;
    }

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
    /// <summary>The recipe behind this row — used to prefill the edit form.</summary>
    public ProjectEmulator Emulator => emulator;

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

/// <summary>
/// The reconcile preview shown before an import: what would be downloaded, what would be created, what
/// already matches, and what differs (and so is left for the user to sort out).
/// </summary>
public sealed class ImportPreviewViewModel
{
    public ImportPreviewViewModel(ReconcilePlan plan)
    {
        Install = plan.PackagesToInstall;
        Create = plan.ToCreate.Select(e => e.PhysicalName).ToList();
        Differs = plan.Divergent.Select(e => $"{e.PhysicalName} — {e.Difference}").ToList();
        MatchCount = plan.MatchCount;
        HasWork = plan.HasWork;
    }

    public IReadOnlyList<string> Install { get; }
    public IReadOnlyList<string> Create { get; }
    public IReadOnlyList<string> Differs { get; }
    public int MatchCount { get; }
    public bool HasWork { get; }

    public bool HasInstall => Install.Count > 0;
    public bool HasCreate => Create.Count > 0;
    public bool HasDiffers => Differs.Count > 0;
    public bool HasMatch => MatchCount > 0;
    public bool ShowNothingToDo => !HasWork;

    public string MatchLine => MatchCount == 1
        ? "1 device already matches — nothing to do"
        : $"{MatchCount} devices already match — nothing to do";
}
