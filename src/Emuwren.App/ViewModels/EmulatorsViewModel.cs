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

    /// <summary>Cancels the logcat stream when the tab closes, the selection changes, or the page does.</summary>
    CancellationTokenSource? _logcat;

    /// <summary>Cancels a start, which blocks until the emulator has finished booting.</summary>
    CancellationTokenSource? _starting;

    /// <summary>Every logcat line received, unfiltered — the filters are applied for display only, so
    /// tightening one and loosening it again doesn't lose history.</summary>
    readonly List<LogcatLine> _log = [];

    public override string Title => "Emulators";

    public event Action<OperationProgressViewModel>? OperationStarted;

    /// <summary>Raised when the create form is ready to be shown — the shell opens it as a modal dialog.</summary>
    public event Action? CreateRequested;

    public ObservableCollection<AvdViewModel> Avds { get; } = [];

    /// <summary>Emulators adb sees that aren't a known AVD — started outside Emuwren, or since deleted.</summary>
    public ObservableCollection<string> Strays { get; } = [];

    /// <summary>The curated form factors a new AVD can be built on — static, no I/O.</summary>
    public IReadOnlyList<DeviceProfile> Devices { get; } = DeviceProfiles.All;

    /// <summary>The system images installed under the SDK root, loaded when the create form opens.</summary>
    public ObservableCollection<SystemImage> Images { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private AvdViewModel? _selected;

    public bool HasSelection => Selected is not null;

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

    // --- Configure tab: advanced (any config.ini key) ---

    /// <summary>Every config.ini key of the selected AVD, editable. Populated on selection change.</summary>
    public ObservableCollection<ConfigEntryViewModel> ConfigKeys { get; } = [];

    /// <summary>The config as last read, to diff against on save so only real changes are written.</summary>
    IReadOnlyDictionary<string, string> _configSnapshot =
        new Dictionary<string, string>(StringComparer.Ordinal);

    // --- Debug tab ---

    public ObservableCollection<LogcatLine> Log { get; } = [];

    [ObservableProperty] private bool _isLogging;
    [ObservableProperty] private string _logSearch = "";
    [ObservableProperty] private LogLevel _logLevel = LogLevel.Verbose;

    public IReadOnlyList<LogLevel> LogLevels =>
        [LogLevel.Verbose, LogLevel.Debug, LogLevel.Info, LogLevel.Warn, LogLevel.Error, LogLevel.Fatal];

    public ObservableCollection<DevicePropertyViewModel> DeviceProperties { get; } = [];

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

            Avds.Clear();
            foreach (var status in statuses) Avds.Add(new AvdViewModel(status));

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
        // A logcat belongs to one device; switching rows must not leave the old stream running.
        StopLogcat();
        Log.Clear();
        DeviceProperties.Clear();
        ScreenshotPath = "";

        // A pending "delete this?" belongs to the row it was opened on. Left up, it would sit there
        // describing the old device while the button deleted the new one.
        IsConfirmingDelete = false;
        _pendingDelete = null;

        LoadHardware(value);
        LoadConfigKeys(value);
        OnPropertyChanged(nameof(CanEditHardware));
    }

    /// <summary>Read the AVD's whole config.ini into the advanced editor, and snapshot it for diffing.</summary>
    void LoadConfigKeys(AvdViewModel? avd)
    {
        ConfigKeys.Clear();
        if (avd is null)
        {
            _configSnapshot = new Dictionary<string, string>(StringComparer.Ordinal);
            return;
        }

        // A config.ini is a few KB — a synchronous read here (like reading Hardware off the loaded AvdInfo)
        // keeps selection instant without a round-trip.
        var entries = _services.Emulators.Store.ReadConfig(avd.Name);
        _configSnapshot = entries.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        foreach (var e in entries)
            ConfigKeys.Add(new ConfigEntryViewModel(e.Key, e.Value) { IsExisting = true });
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

    /// <summary>
    /// Start the selected AVD. The CLI's <c>start</c> blocks until the emulator has finished booting, so
    /// this runs off the UI thread behind the progress checklist and offers a cancel.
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
        try
        {
            await AppServices.RunAsync(() => _services.Emulators.Start(
                avd.Name, cold, line => step.AppendOutput(line), token));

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
            await RefreshAsync();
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
            // Under the working directory, per the project's capture convention — never a temp folder.
            var directory = System.IO.Path.Combine(System.Environment.CurrentDirectory, "captures");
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

    // --- Configure tab ---

    [RelayCommand]
    private async Task SaveHardwareAsync()
    {
        if (Selected is not { } avd) return;

        try
        {
            var hardware = new AvdHardware(
                RamMb: Number(RamText, "RAM"),
                HeapMb: Number(HeapText, "the VM heap"),
                Cores: Number(CoresText, "the core count"),
                ScreenWidth: Number(WidthText, "the screen width"),
                ScreenHeight: Number(HeightText, "the screen height"),
                Density: Number(DensityText, "the screen density"),
                GpuMode: GpuMode,
                ColdBoot: ColdBootAlways);

            await AppServices.RunAsync(() => _services.Emulators.Store.SaveHardware(avd.Name, hardware));

            Note($"Saved {avd.Name}'s hardware. The original config.ini is beside it as config.ini.emuwren.bak.");
            await RefreshAsync();
        }
        catch (ArgumentException ex)
        {
            Fail(ex.Message);
        }
        catch (Exception ex)
        {
            Fail($"Couldn't save it: {ex.Message}");
        }
    }

    /// <summary>Throw the field's edits away and re-read what's on disk.</summary>
    [RelayCommand]
    private void RevertHardware()
    {
        LoadHardware(Selected);
        Message = "";
    }

    /// <summary>Add a blank row to the advanced editor for a brand-new key.</summary>
    [RelayCommand]
    private void AddConfigKey() => ConfigKeys.Add(new ConfigEntryViewModel("", ""));

    /// <summary>Drop a row. Existing keys removed here are deleted from the file on save.</summary>
    [RelayCommand]
    private void RemoveConfigKey(ConfigEntryViewModel? entry)
    {
        if (entry is not null) ConfigKeys.Remove(entry);
    }

    /// <summary>
    /// Write the advanced editor's changes into config.ini. Only the diff against what was read is sent, so
    /// the write stays surgical — keys left untouched, comments and unknown lines all survive
    /// (<see cref="Core.Emulator.AvdStore.SaveConfig"/>).
    /// </summary>
    [RelayCommand]
    private async Task SaveConfigAsync()
    {
        if (Selected is not { } avd) return;

        // Desired state from the rows (blank names dropped; a duplicated key keeps the last row's value).
        var desired = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in ConfigKeys)
        {
            var key = entry.Name.Trim();
            if (key.Length > 0) desired[key] = entry.Value ?? "";
        }

        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in desired)
            if (!_configSnapshot.TryGetValue(key, out var old) || old != value)
                changes[key] = value;
        foreach (var key in _configSnapshot.Keys)
            if (!desired.ContainsKey(key))
                changes[key] = null; // removed row → delete the key

        if (changes.Count == 0)
        {
            Note("No config.ini changes to save.");
            return;
        }

        try
        {
            await AppServices.RunAsync(() => _services.Emulators.Store.SaveConfig(avd.Name, changes));
            Note($"Saved {avd.Name}'s config.ini. The original is beside it as config.ini.emuwren.bak.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Fail($"Couldn't save the config: {ex.Message}");
        }
    }

    // --- Debug tab ---

    [RelayCommand]
    private async Task StartLogcatAsync()
    {
        if (Selected is not { Serial: { } serial } || IsLogging) return;

        _logcat = new CancellationTokenSource();
        var token = _logcat.Token;
        IsLogging = true;

        var buffer = _services.Settings.Get().LogcatBufferLines;

        // IProgress<T> marshals each line onto the UI thread; the stream itself blocks until cancelled,
        // so it has to run on a worker. Awaiting it returns here on the UI thread to clear the flag.
        IProgress<string> sink = new Progress<string>(line => Append(LogcatLine.Parse(line), buffer));
        try
        {
            await Task.Run(() =>
            {
                try { _services.Adb.StreamLogcat(serial, sink.Report, token); }
                catch (OperationCanceledException) { /* the user stopped it */ }
                catch (Exception ex) { sink.Report($"— logcat stopped: {ex.Message}"); }
            }, token);
        }
        catch (OperationCanceledException) { /* stopping is not a failure */ }
        finally
        {
            IsLogging = false;
        }
    }

    [RelayCommand]
    private void StopLogcat()
    {
        _logcat?.Cancel();
        _logcat = null;
        IsLogging = false;
    }

    [RelayCommand]
    private async Task ClearLogAsync()
    {
        _log.Clear();
        Log.Clear();

        // Also clear the device's own buffer, or a restart replays everything just cleared.
        if (Selected is { Serial: { } serial })
        {
            try { await AppServices.RunAsync(() => _services.Adb.ClearLogcat(serial)); }
            catch (Exception ex) { Fail($"Cleared the view, but not the device's buffer: {ex.Message}"); }
        }
    }

    [RelayCommand]
    private async Task LoadPropertiesAsync()
    {
        if (Selected is not { Serial: { } serial }) return;

        try
        {
            var properties = await AppServices.RunAsync(() => _services.Adb.DeviceProperties(serial));
            DeviceProperties.Clear();
            foreach (var (name, value) in properties)
                DeviceProperties.Add(new DevicePropertyViewModel(name, value));
        }
        catch (Exception ex)
        {
            Fail($"Couldn't read the device properties: {ex.Message}");
        }
    }

    /// <summary>
    /// Add a line to the history and, if it passes the filters, to the view. The history is capped so a
    /// chatty device can't grow the process without limit.
    /// </summary>
    void Append(LogcatLine line, int cap)
    {
        _log.Add(line);
        if (_log.Count > cap)
        {
            var excess = _log.Count - cap;
            _log.RemoveRange(0, excess);
            while (Log.Count > 0 && excess-- > 0) Log.RemoveAt(0);
        }

        if (line.Matches(LogLevel, LogSearch)) Log.Add(line);
    }

    partial void OnLogSearchChanged(string value) => ReapplyLogFilter();
    partial void OnLogLevelChanged(LogLevel value) => ReapplyLogFilter();

    /// <summary>Re-derive the visible log from the full history, so loosening a filter brings lines back.</summary>
    void ReapplyLogFilter()
    {
        Log.Clear();
        foreach (var line in _log)
            if (line.Matches(LogLevel, LogSearch)) Log.Add(line);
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
public sealed partial class ConfigEntryViewModel(string name, string value) : ObservableObject
{
    [ObservableProperty] private string _name = name;
    [ObservableProperty] private string _value = value;

    /// <summary>True if the key was read from the file, false if the user just added the row.</summary>
    public bool IsExisting { get; init; }
}
