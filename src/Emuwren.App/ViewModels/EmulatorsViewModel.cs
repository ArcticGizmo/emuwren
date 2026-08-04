using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Operations;
using Emuwren.Core.Projects;
// DiskFootprint only measures a directory — it performs no teardown, and nothing here may.
using Emuwren.Core.Teardown;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The emulator section: the AVD list with a detail pane split three ways —
/// <b>Configure</b> (hardware, straight into <c>config.ini</c>), <b>Run</b> (start / cold boot / stop /
/// wipe / screenshot), and <b>Debug</b> (live logcat and device properties, via adb).
///
/// The Android CLI offers only the lifecycle half; everything on Configure and Debug comes from the SDK's
/// own binaries, which is why this page needs <c>ANDROID_HOME</c> to be right before it can do much.
/// </summary>
public partial class EmulatorsViewModel : PageViewModel, IOperationHost
{
    readonly AppServices _services;
    readonly Navigator _nav;

    /// <summary>Cancels a start: stops both the boot wait and the background launcher it's watching.</summary>
    CancellationTokenSource? _starting;

    public override string Title => "Emulators";

    public event Action<OperationProgressViewModel>? OperationStarted;

    /// <summary>Raised when the create form is ready to be shown — the shell opens it as a modal dialog.</summary>
    public event Action? CreateRequested;

    /// <summary>Raised to open a device's debug view — the shell shows it in its own non-blocking window.</summary>
    public event Action<DebugViewModel>? DebugRequested;

    public ObservableCollection<AvdViewModel> Avds { get; } = [];

    /// <summary>Emulators adb sees that aren't a known AVD — started outside Emuwren, or since deleted.</summary>
    public ObservableCollection<string> Strays { get; } = [];

    /// <summary>The curated form factors a new AVD can be built on — static, no I/O.</summary>
    public IReadOnlyList<DeviceProfile> Devices { get; } = DeviceProfiles.All;

    /// <summary>The system images installed under the SDK root, loaded when the create form opens.</summary>
    public ObservableCollection<SystemImage> Images { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(ShowSelectPrompt))]
    [NotifyPropertyChangedFor(nameof(CanEditHardware))]
    [NotifyPropertyChangedFor(nameof(RamDisplay))]
    [NotifyPropertyChangedFor(nameof(HeapDisplay))]
    [NotifyPropertyChangedFor(nameof(CoresDisplay))]
    [NotifyPropertyChangedFor(nameof(ResolutionDisplay))]
    [NotifyPropertyChangedFor(nameof(DensityDisplay))]
    [NotifyPropertyChangedFor(nameof(GpuDisplay))]
    [NotifyPropertyChangedFor(nameof(ColdBootDisplay))]
    private AvdViewModel? _selected;

    public bool HasSelection => Selected is not null;

    /// <summary>True when there are no AVDs at all — the overview shows an empty-state "New device" button
    /// instead of the "pick a device" hint.</summary>
    public bool HasAvds => Avds.Count > 0;

    /// <summary>Show the "pick a device" hint only when there are devices to pick but none is selected —
    /// with no devices at all, the empty state takes over instead.</summary>
    public bool ShowSelectPrompt => HasAvds && !HasSelection;

    /// <summary>Edit mode: the full-content settings editor replaces the list + overview.</summary>
    [ObservableProperty] private bool _isEditing;

    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private bool _messageIsError;

    public bool HasMessage => Message.Length > 0;

    [ObservableProperty] private string _summary = "Looking for virtual devices…";

    /// <summary>False when adb or emulator.exe can't be found — the page can't do much without them.</summary>
    [ObservableProperty] private bool _toolsReady;

    /// <summary>What's missing, when <see cref="ToolsReady"/> is false.</summary>
    [ObservableProperty] private string _toolsProblem = "";

    // --- The adb server ---
    //
    // Shown here because this is where it matters day to day, and because it gives somewhere to stop it that
    // isn't the Teardown page. adb holds platform-tools open, so a stray server blocks an SDK update or
    // delete — and nearly every adb command starts one implicitly.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdbServerText))]
    private bool _adbServerRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdbServerText))]
    private string _adbServerDetail = "";

    public string AdbServerText => AdbServerRunning
        ? $"adb server: running — {AdbServerDetail}"
        : "adb server: stopped";

    // --- Create ---

    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private string _newDisplayName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDevicePreview))]
    [NotifyPropertyChangedFor(nameof(HasMonitorPreview))]
    [NotifyPropertyChangedFor(nameof(PreviewWidth))]
    [NotifyPropertyChangedFor(nameof(PreviewHeight))]
    [NotifyPropertyChangedFor(nameof(PreviewScreenText))]
    [NotifyPropertyChangedFor(nameof(PreviewDiagonalText))]
    private DeviceProfile? _selectedDevice;

    [ObservableProperty] private SystemImage? _selectedImage;

    [ObservableProperty] private string _newRamText = "";
    [ObservableProperty] private string _newHeapText = "";
    [ObservableProperty] private string _newCoresText = "";

    /// <summary>False when no system image is installed — creation can't proceed, so the form says so and
    /// points at the SDK page instead of offering a dead Create button.</summary>
    [ObservableProperty] private bool _hasImages;

    // --- New-device preview ---
    //
    // The create dialog shows the selected device at a physical scale — pixels ÷ density gives inches — laid
    // over a rectangle for the real monitor, so the device's size reads against something familiar. Both use
    // one scale, chosen so the monitor fits the panel, which makes the device-to-monitor ratio true to life:
    // a phone sits small on the screen, a desktop profile nearly fills it. The monitor size comes from the
    // window (see <see cref="SetMonitor"/>); until it does, a fixed fallback scale draws the device alone.

    /// <summary>The panel the monitor rectangle is fitted into, in on-screen pixels.</summary>
    const double MonitorFitWidth = 300.0;
    const double MonitorFitHeight = 236.0;

    /// <summary>On-screen pixels per physical inch when no monitor size is known yet — enough that the
    /// largest device profile (a 12" desktop) still fits the panel on its own.</summary>
    const double FallbackPixelsPerInch = 20.0;

    double _monitorWidthInches;
    double _monitorHeightInches;

    bool HasMonitor => _monitorWidthInches > 0 && _monitorHeightInches > 0;

    /// <summary>Pixels per physical inch: sized to fit the monitor once known, else the fallback.</summary>
    double PreviewScale => HasMonitor
        ? Math.Min(MonitorFitWidth / _monitorWidthInches, MonitorFitHeight / _monitorHeightInches)
        : FallbackPixelsPerInch;

    /// <summary>True once a device is chosen, so the preview panel can hide until then.</summary>
    public bool HasDevicePreview => SelectedDevice is not null;

    /// <summary>True once the monitor's size is known, so its backdrop rectangle can show.</summary>
    public bool HasMonitorPreview => HasMonitor && HasDevicePreview;

    /// <summary>The monitor backdrop's on-screen width, at the shared scale.</summary>
    public double MonitorPreviewWidth => HasMonitor ? _monitorWidthInches * PreviewScale : 0;

    /// <summary>The monitor backdrop's on-screen height, at the shared scale.</summary>
    public double MonitorPreviewHeight => HasMonitor ? _monitorHeightInches * PreviewScale : 0;

    /// <summary>The device rectangle's on-screen width, at the shared scale.</summary>
    public double PreviewWidth => DeviceInches(SelectedDevice?.Width) * PreviewScale;

    /// <summary>The device rectangle's on-screen height, at the shared scale.</summary>
    public double PreviewHeight => DeviceInches(SelectedDevice?.Height) * PreviewScale;

    double DeviceInches(int? pixels)
        => SelectedDevice is { Density: > 0 } device && pixels is { } px ? px / (double)device.Density : 0;

    /// <summary>"1080 × 2400 · 420 dpi" for the chosen device, or blank.</summary>
    public string PreviewScreenText => SelectedDevice?.ScreenSummary ?? "";

    /// <summary>The device's diagonal in inches — its "screen size", e.g. "6.3″ diagonal".</summary>
    public string PreviewDiagonalText
    {
        get
        {
            if (SelectedDevice is not { Density: > 0 } d) return "";
            var diagonal = Math.Sqrt((double)d.Width * d.Width + (double)d.Height * d.Height) / d.Density;
            return $"{diagonal.ToString("0.0", CultureInfo.InvariantCulture)}″ diagonal";
        }
    }

    /// <summary>"On a ~24″ monitor" — names the backdrop's real diagonal, or blank until it's measured.</summary>
    public string MonitorLabel
    {
        get
        {
            if (!HasMonitor) return "";
            var diagonal = Math.Sqrt(_monitorWidthInches * _monitorWidthInches
                                     + _monitorHeightInches * _monitorHeightInches);
            return $"On a ~{diagonal.ToString("0", CultureInfo.InvariantCulture)}″ monitor";
        }
    }

    /// <summary>
    /// Record the monitor's physical size so the preview can draw it behind the device at a shared scale.
    /// Called by the create window once it knows which screen it's on. Approximate by design — it uses the
    /// screen's logical size (what Windows reports at 96 dpi), which is a good-enough yardstick, not an EDID
    /// measurement.
    /// </summary>
    public void SetMonitor(double widthInches, double heightInches)
    {
        _monitorWidthInches = widthInches > 0 ? widthInches : 0;
        _monitorHeightInches = heightInches > 0 ? heightInches : 0;

        OnPropertyChanged(nameof(HasMonitorPreview));
        OnPropertyChanged(nameof(MonitorPreviewWidth));
        OnPropertyChanged(nameof(MonitorPreviewHeight));
        OnPropertyChanged(nameof(MonitorLabel));
        OnPropertyChanged(nameof(PreviewWidth));
        OnPropertyChanged(nameof(PreviewHeight));
    }

    // --- Configure tab (bound as text so partial input doesn't fight the user) ---

    [ObservableProperty] private string _ramText = "";
    [ObservableProperty] private string _heapText = "";
    [ObservableProperty] private string _coresText = "";
    [ObservableProperty] private string _widthText = "";
    [ObservableProperty] private string _heightText = "";
    [ObservableProperty] private string _densityText = "";
    [ObservableProperty] private string? _gpuMode;
    [ObservableProperty] private bool _coldBootAlways;

    public IReadOnlyList<string> GpuModes => AvdHardware.GpuModes;

    /// <summary>
    /// Hardware can only be edited while the AVD is stopped — the emulator reads <c>config.ini</c> at launch
    /// and writes its own derived files, so editing underneath a running instance is ignored at best.
    /// </summary>
    public bool CanEditHardware => Selected is { IsRunning: false };

    // --- Overview (read-only) ---
    //
    // The selected device's saved hardware, formatted for the overview. Read straight off the loaded AVD
    // rather than the editable text buffer, so entering Edit and backing out without saving never leaves the
    // overview showing values that were never written.

    AvdHardware? SelectedHardware => Selected?.Avd.Hardware;

    public string RamDisplay => WithUnit(SelectedHardware?.RamMb, " MB");
    public string HeapDisplay => WithUnit(SelectedHardware?.HeapMb, " MB");
    public string CoresDisplay => WithUnit(SelectedHardware?.Cores, "");
    public string DensityDisplay => WithUnit(SelectedHardware?.Density, " dpi");

    public string ResolutionDisplay =>
        SelectedHardware is { ScreenWidth: { } w, ScreenHeight: { } h } ? $"{w} × {h} px" : "—";

    public string GpuDisplay => SelectedHardware?.GpuMode is { Length: > 0 } gpu ? gpu : "—";

    public string ColdBootDisplay =>
        SelectedHardware?.ColdBoot == true ? "Always cold boot" : "Uses snapshots when available";

    static string WithUnit(int? value, string unit) =>
        value is { } n ? n.ToString(CultureInfo.InvariantCulture) + unit : "—";

    // --- Configure tab: advanced (any config.ini key) ---

    /// <summary>
    /// Every config.ini key of the selected AVD, editable — live keys and commented-out ones alike, the
    /// latter flagged <see cref="ConfigEntryViewModel.IsCommented"/> so they can be toggled in place.
    /// Populated on selection change. The editor shows <see cref="VisibleConfigKeys"/>, this list's search
    /// projection.
    /// </summary>
    public ObservableCollection<ConfigEntryViewModel> ConfigKeys { get; } = [];

    /// <summary>The config keys the search matches — what the advanced editor actually lists.</summary>
    public ObservableCollection<ConfigEntryViewModel> VisibleConfigKeys { get; } = [];

    /// <summary>The advanced editor's search box; matches key names and descriptions, camelCase-aware.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfigFilterSummary))]
    private string _configSearch = "";

    /// <summary>"12 of 156 keys" while a search is active, blank otherwise.</summary>
    public string ConfigFilterSummary => ConfigSearch.Trim().Length == 0
        ? ""
        : $"{VisibleConfigKeys.Count} of {ConfigKeys.Count} keys";

    partial void OnConfigSearchChanged(string value) => RefilterConfig();

    /// <summary>Re-derive <see cref="VisibleConfigKeys"/> from the search. Blank-named (new) rows always show.</summary>
    void RefilterConfig()
    {
        VisibleConfigKeys.Clear();
        foreach (var entry in ConfigKeys)
            if (entry.Name.Trim().Length == 0
                || ConfigKeySearch.Matches(entry.Name, entry.Spec?.Description, ConfigSearch))
                VisibleConfigKeys.Add(entry);

        OnPropertyChanged(nameof(ConfigFilterSummary));
    }

    /// <summary>Each key's value and comment state as last read, to diff against on save.</summary>
    IReadOnlyDictionary<string, (string Value, bool Commented)> _configSnapshot =
        new Dictionary<string, (string, bool)>(StringComparer.Ordinal);

    /// <summary>The emulator's config.ini schema, loaded with the keys so each row can validate against it.</summary>
    HardwareSchema _hardwareSchema = HardwareSchema.Empty;

    /// <summary>Where the last screenshot went, so the message can name it.</summary>
    [ObservableProperty] private string _screenshotPath = "";

    public EmulatorsViewModel(AppServices services, Navigator nav)
    {
        _services = services;
        _nav = nav;
        _services.StateChanged += () => _ = RefreshAsync();
    }

    protected override void OnActivated() => _ = RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            var tools = _services.Tools;
            ToolsReady = tools.HasAdb && tools.HasEmulator;
            ToolsProblem = ToolsReady
                ? ""
                : tools.SdkRoot is not { Length: > 0 }
                    ? "ANDROID_HOME isn't set, so Emuwren can't find adb or the emulator. Fix that on Home."
                    : !tools.HasAdb
                        ? "The platform-tools package isn't installed, so device state, logs and screenshots are unavailable. Install it from the SDK page."
                        : "The emulator package isn't installed. Install it from the SDK page.";

            // Read from the process list, so refreshing this page never starts a server that wasn't there.
            var adbStatus = await AppServices.RunAsync(() => _services.AdbServer.Status());
            AdbServerRunning = adbStatus.Running;
            AdbServerDetail = adbStatus.Describe;

            var previous = Selected?.Name;
            var statuses = await AppServices.RunAsync(() => _services.Emulators.List());
            var strays = await AppServices.RunAsync(() => _services.Emulators.Unmatched());

            // Which known project(s) each device belongs to — derived from its name, so nothing is stored on
            // the AVD. Reading the project files is cheap disk I/O; a missing/corrupt one is just skipped.
            var tagIndex = await AppServices.RunAsync(() => ProjectTagIndex.Build(
                _services.Settings.Get().KnownProjects
                    .Select(ProjectStore.Read)
                    .Where(p => p is not null)
                    .Select(p => p!)));

            Avds.Clear();
            foreach (var status in statuses)
                Avds.Add(new AvdViewModel(status, ProjectTagIndex.For(tagIndex, status.Avd.Name)));
            OnPropertyChanged(nameof(HasAvds));
            OnPropertyChanged(nameof(ShowSelectPrompt));

            Strays.Clear();
            foreach (var stray in strays)
                Strays.Add($"{stray.Serial} — {stray.AvdName ?? "unknown AVD"} ({stray.State})");

            NavCount = statuses.Count(s => s.IsRunning);
            Summary = statuses.Count switch
            {
                0 => "No virtual devices yet.",
                1 => "1 virtual device.",
                _ => $"{statuses.Count} virtual devices, {statuses.Count(s => s.IsRunning)} running.",
            };

            // Keep the user's selection across a refresh; a running/stopped transition replaces the row.
            Selected = previous is not null
                ? Avds.FirstOrDefault(a => a.Name == previous) ?? Avds.FirstOrDefault()
                : Avds.FirstOrDefault();
        }
        catch (Exception ex)
        {
            Fail($"Couldn't list virtual devices: {ex.Message}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    partial void OnSelectedChanged(AvdViewModel? value)
    {
        ScreenshotPath = "";

        // Nothing left to edit if the selection is gone — don't strand the editor over a blank device.
        if (value is null) IsEditing = false;

        // A pending "delete this?" belongs to the row it was opened on. Left up, it would sit there
        // describing the old device while the button deleted the new one.
        IsConfirmingDelete = false;
        _pendingDelete = null;

        LoadHardware(value);
        LoadConfigKeys(value);
    }

    /// <summary>Read the AVD's whole config.ini into the advanced editor, and snapshot it for diffing.</summary>
    void LoadConfigKeys(AvdViewModel? avd)
    {
        ConfigKeys.Clear();
        ConfigSearch = "";
        if (avd is null)
        {
            _configSnapshot = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
            RefilterConfig();
            return;
        }

        // A config.ini is a few KB — a synchronous read here (like reading Hardware off the loaded AvdInfo)
        // keeps selection instant without a round-trip. Live and commented keys are read separately, both as
        // editable rows so a commented key can be tweaked or re-enabled in place, then listed alphabetically
        // together so a key sits in the same spot whether or not it's commented. Each row carries the schema
        // so it can validate its value and describe its key.
        _hardwareSchema = _services.Emulators.HardwareSchema();
        var snapshot = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        var rows = new List<ConfigEntryViewModel>();

        foreach (var e in _services.Emulators.Store.ReadConfig(avd.Name))
        {
            rows.Add(new ConfigEntryViewModel(e.Key, e.Value, _hardwareSchema) { IsExisting = true });
            snapshot[e.Key] = (e.Value, false);
        }
        foreach (var e in _services.Emulators.Store.ReadCommentedConfig(avd.Name))
        {
            rows.Add(new ConfigEntryViewModel(e.Key, e.Value, _hardwareSchema)
                { IsExisting = true, IsCommented = true });
            snapshot[e.Key] = (e.Value, true);
        }

        foreach (var row in rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            ConfigKeys.Add(row);

        _configSnapshot = snapshot;
        RefilterConfig();
    }

    void LoadHardware(AvdViewModel? avd)
    {
        var hardware = avd?.Avd.Hardware;
        RamText = Text(hardware?.RamMb);
        HeapText = Text(hardware?.HeapMb);
        CoresText = Text(hardware?.Cores);
        WidthText = Text(hardware?.ScreenWidth);
        HeightText = Text(hardware?.ScreenHeight);
        DensityText = Text(hardware?.Density);
        GpuMode = hardware?.GpuMode;
        ColdBootAlways = hardware?.ColdBoot ?? false;
    }

    // --- Create ---

    [RelayCommand]
    private async Task BeginCreateAsync()
    {
        Message = "";
        IsCreating = true;

        try
        {
            // The device list is static; only the installed images need a disk scan.
            var images = await AppServices.RunAsync(() => _services.Emulators.SystemImages());
            Images.Clear();
            foreach (var image in images) Images.Add(image);
            HasImages = Images.Count > 0;

            // Records compare by value, so a re-scan keeps the current selection if it's still installed.
            SelectedImage ??= Images.FirstOrDefault();
            SelectedDevice ??= Devices.FirstOrDefault(d => d.Id == "medium_phone") ?? Devices.FirstOrDefault();
            if (NewName.Length == 0) NewName = SuggestName();
        }
        catch (Exception ex)
        {
            IsCreating = false;
            Fail($"Couldn't read the installed system images: {ex.Message}");
            return;
        }

        // Open the modal now that the form is populated. IsCreating stays true for the dialog's lifetime;
        // dropping it to false (here on failure, on Cancel, or once Create commits) is what closes it.
        CreateRequested?.Invoke();
    }

    [RelayCommand]
    private void CancelCreate() => IsCreating = false;

    /// <summary>Prefill the resource fields from the device's defaults when the form's device changes.</summary>
    partial void OnSelectedDeviceChanged(DeviceProfile? value)
    {
        if (value is null) return;
        NewRamText = value.RamMb.ToString(CultureInfo.InvariantCulture);
        NewHeapText = value.HeapMb.ToString(CultureInfo.InvariantCulture);
        NewCoresText = value.Cores.ToString(CultureInfo.InvariantCulture);
        if (NewName.Length == 0) NewName = SuggestName();
    }

    /// <summary>A first-guess name: the device id and the image's API, e.g. <c>medium_phone_api36</c>.</summary>
    string SuggestName()
    {
        var device = SelectedDevice?.Id ?? "avd";
        var api = SelectedImage?.ApiLabel is { Length: > 0 } a ? "_api" + a : "";
        return device + api;
    }

    /// <summary>
    /// Create the AVD from the form, by synthesising its files (see <see cref="EmulatorService.Create"/>).
    /// No system image is downloaded — the picker only offers ones already installed — so this is quick, but
    /// it runs behind the same progress modal as every other operation.
    /// </summary>
    [RelayCommand]
    private async Task CreateAsync()
    {
        if (IsBusy) return;

        if (SelectedDevice is not { } device) { Fail("Pick a device to base it on."); return; }
        if (SelectedImage is not { } image)
        {
            Fail("Pick a system image. If the list is empty, install one from the SDK page first.");
            return;
        }

        AvdBlueprint blueprint;
        try
        {
            blueprint = new AvdBlueprint(
                Name: NewName.Trim(),
                DisplayName: NewDisplayName.Trim(),
                Device: device,
                Image: image,
                RamMb: Number(NewRamText, "RAM"),
                HeapMb: Number(NewHeapText, "the VM heap"),
                Cores: Number(NewCoresText, "the core count"));
            blueprint.Validate();
        }
        catch (ArgumentException ex)
        {
            // The form is still open — the error belongs beside the fields it's about.
            Fail(ex.Message);
            return;
        }

        // Everything checks out, so close the modal before the progress checklist opens — a modal dialog
        // would otherwise sit on top of it. From here on, success or failure is reported in that window.
        IsCreating = false;

        var modal = new OperationProgressViewModel($"Creating an AVD called “{blueprint.Name}”");
        modal.Load(EmulatorService.PlanCreate(blueprint.Name));
        OperationStarted?.Invoke(modal);

        IsBusy = true;
        try
        {
            var progress = new Progress<OperationStepProgress>(modal.Apply);
            var created = await AppServices.RunAsync(() => _services.Emulators.Create(blueprint, progress));

            NewName = "";
            NewDisplayName = "";
            modal.Finish($"Created “{created}”.", OperationStepState.Done);
            Note($"Created “{created}”.");
            await RefreshAsync();
            Selected = Avds.FirstOrDefault(a => a.Name == created) ?? Selected;
        }
        catch (Exception ex)
        {
            modal.Finish($"Couldn't create it: {ex.Message}", OperationStepState.Error);
            Fail($"Couldn't create it: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    // --- Run tab ---

    [RelayCommand]
    private Task StartAsync() => StartInternal(cold: false);

    [RelayCommand]
    private Task ColdBootAsync() => StartInternal(cold: true);

    /// <summary>How often the boot wait re-asks adb whether the device has come up.</summary>
    static readonly TimeSpan StartPollInterval = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// Start the selected AVD, finishing when adb reports it booted rather than when the launcher exits.
    ///
    /// The CLI's <c>emulator start</c> does <b>not</b> return when the device is ready — it stays attached
    /// for the emulator's whole lifetime and returns only when it's closed (the plan's "blocks until ready"
    /// note is wrong). Waiting on it would leave the spinner up, and the list stuck off "Running", until
    /// shutdown. So the launcher runs in the background while this polls adb's own readiness signal, which
    /// is up the moment the device boots — and is what the list already shows as "Running" after a refresh.
    /// </summary>
    async Task StartInternal(bool cold)
    {
        if (Selected is not { } avd || IsBusy) return;

        var modal = new OperationProgressViewModel(
            cold ? $"Cold-booting {avd.Name}" : $"Starting {avd.Name}");
        var step = modal.AddStep("start", cold ? "Boot from scratch" : "Boot the emulator");
        OperationStarted?.Invoke(modal);

        _starting?.Cancel();
        _starting = new CancellationTokenSource();
        var token = _starting.Token;

        IsBusy = true;
        step.State = OperationStepState.Running;

        // The launcher blocks for the emulator's lifetime, so it's fire-and-forget: the boot is detected
        // through adb below, not by awaiting this.
        var launch = AppServices.RunAsync(() => _services.Emulators.Start(
            avd.Name, cold, line => step.AppendOutput(line), token));

        try
        {
            await WaitUntilRunningAsync(avd.Name, launch, token);

            step.State = OperationStepState.Done;
            modal.Finish($"{avd.Name} is up.", OperationStepState.Done);
            Note($"{avd.Name} is running.");
        }
        catch (OperationCanceledException)
        {
            step.State = OperationStepState.Warning;
            modal.Finish("Cancelled — the emulator may still be starting.", OperationStepState.Warning);
        }
        catch (Exception ex)
        {
            step.State = OperationStepState.Error;
            modal.Finish($"Couldn't start it: {ex.Message}", OperationStepState.Error);
            Fail(ex.Message);
        }
        finally
        {
            IsBusy = false;
            // The launcher outlives this wait — it holds the emulator until shutdown. Observe it so its
            // eventual exit (or a failure) isn't an unobserved task exception; its result is no longer ours.
            _ = launch.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Wait until adb reports <paramref name="name"/> booted (device state <c>device</c>), polling rather
    /// than blocking on the launcher — which stays attached for the emulator's whole lifetime. Fails fast if
    /// the launcher exits before the device is ready: that's a start that never made it. Without adb there's
    /// no readiness signal, so it falls back to awaiting the launcher itself.
    /// </summary>
    async Task WaitUntilRunningAsync(string name, Task launch, CancellationToken token)
    {
        if (!_services.Tools.HasAdb)
        {
            await launch;
            return;
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();

            var statuses = await AppServices.RunAsync(() => _services.Emulators.List(token));
            if (statuses.Any(s => s.IsReady && string.Equals(s.Avd.Name, name, StringComparison.OrdinalIgnoreCase)))
                return;

            // Launcher already gone but the device never came up — surface it rather than polling forever.
            if (launch.IsCompleted)
            {
                await launch; // rethrows the launcher's own error, if it had one
                throw new InvalidOperationException(
                    $"{name} didn't come up — the launcher exited before the device was ready.");
            }

            await Task.Delay(StartPollInterval, token);
        }
    }

    /// <summary>Give up waiting for a boot. The emulator itself carries on — this only stops the wait.</summary>
    [RelayCommand]
    private void CancelStart() => _starting?.Cancel();

    [RelayCommand]
    private async Task StopAsync()
    {
        if (Selected is not { } avd) return;
        await Do($"Stopped {avd.Name}.", () => _services.Emulators.Stop(avd.Name));
    }

    // --- Delete ---

    [ObservableProperty] private bool _isConfirmingDelete;

    /// <summary>What's about to be destroyed, named and measured. Read once when the prompt opens.</summary>
    [ObservableProperty] private string _deleteDetail = "";

    /// <summary>
    /// The AVD the open confirmation refers to, captured rather than re-read from <see cref="Selected"/>.
    /// Selection changes close the prompt, but the name is pinned here so the delete can only ever hit the
    /// device the user was actually looking at when they agreed to it.
    /// </summary>
    string? _pendingDelete;

    /// <summary>
    /// Ask before deleting. An AVD's directory holds its disk images <i>and its user data</i> — installed
    /// apps, accounts, whatever was on the device — and none of it is recoverable. Every other destructive
    /// action in Emuwren is confirmed; this one used to go through on a single click.
    /// </summary>
    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (Selected is not { } avd || IsBusy) return;

        if (avd.IsRunning)
        {
            // The service refuses this too, but saying so here beats a greyed-out button with no reason.
            Fail($"Stop “{avd.Name}” before deleting it.");
            return;
        }

        Message = "";
        // Measuring walks the directory, so it goes off the UI thread like every other disk read.
        var footprint = await AppServices.RunAsync(() => DiskFootprint.Measure(avd.Avd.Directory));

        DeleteDetail = footprint is not null
            ? $"{avd.Avd.Directory} ({footprint.SizeText})"
            : avd.Avd.Directory;

        // Measuring is asynchronous, so the row could have changed under us while it ran.
        if (Selected != avd) return;

        _pendingDelete = avd.Name;
        IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsConfirmingDelete = false;
        _pendingDelete = null;
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (_pendingDelete is not { Length: > 0 } name) return;

        IsConfirmingDelete = false;
        _pendingDelete = null;
        await Do($"Deleted {name}.", () => _services.Emulators.Remove(name));
    }

    [RelayCommand]
    private async Task WipeDataAsync()
    {
        if (Selected is not { } avd) return;
        await Do($"Wiped {avd.Name}'s data.", () => _services.Emulators.WipeData(avd.Name));
    }

    [RelayCommand]
    private async Task ScreenshotAsync()
    {
        if (Selected is not { Serial: { } serial } avd) return;

        IsBusy = true;
        try
        {
            // The store's captures folder (a sibling of settings.json), so an installed build writes to a
            // stable per-user location that survives updates — not the volatile install directory.
            var directory = _services.Paths.CapturesDir;
            var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var path = System.IO.Path.Combine(directory, $"{stamp}-{avd.Name}.png");

            await AppServices.RunAsync(() => _services.Adb.Screenshot(serial, path));
            ScreenshotPath = path;
            Note($"Saved {path}.");
        }
        catch (Exception ex)
        {
            Fail($"Couldn't take a screenshot: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Open the captures folder in the file manager — revealing the last screenshot selected when there is
    /// one, otherwise just opening the folder (created if the first shot hasn't been taken yet, so the button
    /// always leads somewhere). Same capture location <see cref="ScreenshotAsync"/> writes to.
    /// </summary>
    [RelayCommand]
    private void OpenCapturesFolder()
    {
        var directory = _services.Paths.CapturesDir;
        try
        {
            if (ScreenshotPath is { Length: > 0 } shot && System.IO.File.Exists(shot))
            {
                // Explorer opens the folder with the file highlighted.
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{shot}\""));
            }
            else
            {
                System.IO.Directory.CreateDirectory(directory);
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Fail($"Couldn't open the captures folder: {ex.Message}");
        }
    }

    // --- Advanced config.ini editor ---

    /// <summary>Add a blank live row to the advanced editor for a brand-new key.</summary>
    [RelayCommand]
    private void AddConfigKey()
    {
        var entry = new ConfigEntryViewModel("", "", _hardwareSchema);
        ConfigKeys.Add(entry);
        VisibleConfigKeys.Add(entry); // a new blank row always shows, even under an active search
    }

    /// <summary>
    /// Toggle a key between live and commented-out, in place — the row stays visible and editable either
    /// way, so it can be re-enabled or tweaked. The change reaches the file on the next save.
    /// </summary>
    [RelayCommand]
    private void ToggleComment(ConfigEntryViewModel? entry)
    {
        if (entry is not null) entry.IsCommented = !entry.IsCommented;
    }

    /// <summary>
    /// Write the advanced editor's changes into config.ini on their own. Only the diff against what was read
    /// is sent, so the write stays surgical (<see cref="Core.Emulator.AvdStore.SaveConfig"/>). The editor's
    /// Save button uses <see cref="SaveEditAsync"/> instead — this stays for direct/programmatic saves.
    /// </summary>
    [RelayCommand]
    private async Task SaveConfigAsync()
    {
        if (Selected is not { } avd) return;

        var edits = BuildConfigEdits();
        if (edits.Count == 0)
        {
            Note("No config.ini changes to save.");
            return;
        }

        try
        {
            await AppServices.RunAsync(() => _services.Emulators.Store.SaveConfig(avd.Name, edits));
            Note($"Saved {avd.Name}'s config.ini. The original is beside it as config.ini.emuwren.bak.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Fail($"Couldn't save the config: {ex.Message}");
        }
    }

    /// <summary>
    /// The config.ini edits to apply: each advanced row (value + comment state) that differs from the
    /// snapshot read on selection. Toggling a key's comment state or editing its value both surface here;
    /// blank-named rows are dropped. Existing keys keep their names (read-only), so nothing is ever removed —
    /// disabling a key means commenting it out.
    /// </summary>
    List<ConfigEdit> BuildConfigEdits()
    {
        // Desired state from the rows (blank names dropped; a duplicated key keeps the last row's).
        var desired = new Dictionary<string, (string Value, bool Commented)>(StringComparer.Ordinal);
        foreach (var entry in ConfigKeys)
        {
            var key = entry.Name.Trim();
            if (key.Length > 0) desired[key] = (entry.Value ?? "", entry.IsCommented);
        }

        var edits = new List<ConfigEdit>();
        foreach (var (key, want) in desired)
            if (!_configSnapshot.TryGetValue(key, out var had) || had != want)
                edits.Add(new ConfigEdit(key, want.Value, want.Commented));
        return edits;
    }

    // --- Edit ---

    /// <summary>Open the full-content settings editor for the selected device.</summary>
    [RelayCommand]
    private void BeginEdit()
    {
        if (Selected is null) return;
        Message = "";
        IsEditing = true;
    }

    /// <summary>
    /// Open the selected AVD's config.ini in the OS default editor, for raw edits alongside the in-app one.
    /// It shows what's on disk, so the in-app editor's unsaved changes aren't reflected until they're saved.
    /// </summary>
    [RelayCommand]
    private void OpenConfigFile()
    {
        if (Selected is not { } avd) return;

        var path = System.IO.Path.Combine(avd.Avd.Directory, "config.ini");
        if (!System.IO.File.Exists(path))
        {
            Fail($"There's no config.ini at {path}.");
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            Note($"Opened {path} in your default editor.");
        }
        catch (Exception ex)
        {
            Fail($"Couldn't open config.ini: {ex.Message}");
        }
    }

    /// <summary>
    /// The editor's one Save: persist the hardware fields and the advanced config edits together — a single
    /// backup and write (<see cref="Core.Emulator.AvdStore.SaveEdit"/>) — then leave the editor. A bad field
    /// keeps the editor open with the error rather than touching disk.
    /// </summary>
    [RelayCommand]
    private async Task SaveEditAsync()
    {
        if (Selected is not { } avd) return;

        AvdHardware hardware;
        try
        {
            hardware = new AvdHardware(
                RamMb: Number(RamText, "RAM"),
                HeapMb: Number(HeapText, "the VM heap"),
                Cores: Number(CoresText, "the core count"),
                ScreenWidth: Number(WidthText, "the screen width"),
                ScreenHeight: Number(HeightText, "the screen height"),
                Density: Number(DensityText, "the screen density"),
                GpuMode: GpuMode,
                ColdBoot: ColdBootAlways);
            hardware.Validate();
        }
        catch (ArgumentException ex)
        {
            Fail(ex.Message);
            return;
        }

        // A live config key whose value doesn't fit its schema type blocks the save — comment the row out to
        // park a value that isn't valid yet. Enum warnings don't block.
        if (ConfigKeys.FirstOrDefault(e => !e.IsCommented && e.HasIssue && e.IsError) is { } invalid)
        {
            Fail($"“{invalid.Name}” isn't valid: {invalid.Issue}");
            return;
        }

        var edits = BuildConfigEdits();

        try
        {
            await AppServices.RunAsync(() => _services.Emulators.Store.SaveEdit(avd.Name, hardware, edits));
            IsEditing = false;
            Note($"Saved {avd.Name}. The original config.ini is beside it as config.ini.emuwren.bak.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Fail($"Couldn't save it: {ex.Message}");
        }
    }

    /// <summary>
    /// Leave the editor and discard any unsaved field edits, re-reading the AVD off disk so a later re-open
    /// starts clean.
    /// </summary>
    [RelayCommand]
    private void CancelEdit()
    {
        IsEditing = false;
        LoadHardware(Selected);
        LoadConfigKeys(Selected);
        Message = "";
    }

    // --- Debug ---

    /// <summary>
    /// Open the selected device's debug view in its own non-blocking window and start streaming its log. The
    /// window captures this device's serial, so the main window is free to move on and start others.
    /// </summary>
    [RelayCommand]
    private void OpenDebug()
    {
        if (Selected is not { Serial: { Length: > 0 } serial } avd) return;

        var debug = new DebugViewModel(_services, serial, avd.Name);
        DebugRequested?.Invoke(debug);
        debug.StartLogcatCommand.Execute(null);
    }

    // --- Plumbing ---

    async Task Do(string success, Action work)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await AppServices.RunAsync(work);
            Note(success);
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Stop the adb server. Harmless — the next adb command starts it again — but it releases the lock it
    /// holds on <c>platform-tools</c>, which is what blocks updating or deleting the SDK.
    /// </summary>
    [RelayCommand]
    private async Task StopAdbServerAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var result = await AppServices.RunAsync(() => _services.AdbServer.Stop());
            if (result.Stopped) Note(result.Message); else Fail(result.Message);
        }
        catch (Exception ex)
        {
            Fail($"Couldn't stop the adb server: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            // Stopping adb loses the device list, so this has to re-read.
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private void GoToSdk() => _nav.GoToSdk();

    [RelayCommand]
    private void GoHome() => _nav.GoHome();

    static string Text(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <summary>Parse a field, treating blank as "leave it alone" and gibberish as a legible error.</summary>
    static int? Number(string text, string what)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new ArgumentException($"“{text.Trim()}” isn't a number for {what}.");
    }

    void Note(string message)
    {
        Message = message;
        MessageIsError = false;
    }

    void Fail(string message)
    {
        Message = message;
        MessageIsError = true;
    }
}

/// <summary>One row on the Debug tab's property list.</summary>
public sealed record DevicePropertyViewModel(string Name, string Value);

/// <summary>
/// One editable config.ini key on the Configure tab's advanced editor. <see cref="IsExisting"/> is false
/// for a row the user just added, which the view lets them name; existing keys keep their name read-only.
/// </summary>
public sealed partial class ConfigEntryViewModel : ObservableObject
{
    readonly HardwareSchema _schema;

    public ConfigEntryViewModel(string name, string value, HardwareSchema? schema = null)
    {
        _schema = schema ?? HardwareSchema.Empty;
        _name = name;
        _value = value;
        Revalidate();
    }

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _value;

    /// <summary>
    /// True when the key is commented out — kept in the file as <c>#key=value</c> and ignored by the
    /// emulator, but still shown (greyed, italic) and editable so it can be tweaked or re-enabled.
    /// </summary>
    [ObservableProperty] private bool _isCommented;

    /// <summary>True if the key was read from the file, false if the user just added the row.</summary>
    public bool IsExisting { get; init; }

    // --- Schema (from the emulator's hardware-properties.ini) ---

    /// <summary>This key's schema entry, or null if it isn't a known hardware property.</summary>
    public HardwareProperty? Spec => _schema.Get(Name);

    /// <summary>True when the key is in the schema — so the row can show its type and description.</summary>
    public bool HasSpec => Spec is not null;

    /// <summary>Type, default, allowed values and description — the row's tooltip. Null for unknown keys.</summary>
    public string? Hint
    {
        get
        {
            if (Spec is not { } s) return null;

            var head = s.Default is { Length: > 0 } d ? $"{TypeLabel(s.Type)} · default {d}" : TypeLabel(s.Type);
            if (s.Enum.Count > 0) head += $"\nOptions: {string.Join(", ", s.Enum)}";
            if (s.Description is { Length: > 0 } desc) head += $"\n{desc}";
            return head;
        }
    }

    /// <summary>The validation message, or null when the value is fine (or the row is commented/unknown).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIssue))]
    private string? _issue;

    /// <summary>True when <see cref="Issue"/> is a hard error (a type mismatch) rather than a soft warning.</summary>
    [ObservableProperty] private bool _isError;

    public bool HasIssue => Issue is { Length: > 0 };

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(Spec));
        OnPropertyChanged(nameof(HasSpec));
        OnPropertyChanged(nameof(Hint));
        Revalidate();
    }

    partial void OnValueChanged(string value) => Revalidate();
    partial void OnIsCommentedChanged(bool value) => Revalidate();

    /// <summary>Re-check the value against its schema. Commented and unknown keys have nothing to flag.</summary>
    void Revalidate()
    {
        if (IsCommented || Spec is not { } spec)
        {
            Issue = null;
            IsError = false;
            return;
        }

        var result = spec.Validate(Value);
        Issue = result.Message;
        IsError = result.Status == HardwareValueStatus.Error;
    }

    static string TypeLabel(HardwarePropertyType type) => type switch
    {
        HardwarePropertyType.Boolean => "yes / no",
        HardwarePropertyType.Integer => "whole number",
        HardwarePropertyType.DiskSize => "size, e.g. 512M",
        _ => "text",
    };
}
