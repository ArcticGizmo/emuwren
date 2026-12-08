using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Emuwren.App.ViewModels;
using Emuwren.App.Views;
using Emuwren.Core.Changelog;
using Emuwren.Core.Operations;

namespace Emuwren.App.Rendering;

/// <summary>
/// Renders the app's views to PNG on a headless Skia platform, so the UI can be eyeballed without a
/// display. Invoked via <c>emuwren render &lt;dir&gt;</c>.
/// </summary>
internal static class HeadlessRenderer
{
    public static int RenderAll(string outDir)
    {
        Directory.CreateDirectory(outDir);
        try
        {
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont()
                .SetupWithoutStarting();

            // A temp store root, so a render never reads or writes the real settings file.
            var root = Path.Combine(Path.GetTempPath(), "emuwren-render-" + Guid.NewGuid().ToString("N"));
            try
            {
                var services = new AppServices(root);
                var vm = new MainWindowViewModel(services);

                foreach (var page in vm.Pages)
                {
                    vm.CurrentPage = page;

                    // Home populates itself off the UI thread, and starts doing so in its constructor —
                    // so asking it to refresh again just hits its own reentrancy guard. Wait for the
                    // in-flight one to land instead, or the capture shows "Checking…" and nothing else.
                    if (page is HomeViewModel home)
                        PumpUntil(() => !home.IsRefreshing && home.Steps.Count > 0);

                    // The SDK page loads lazily on activation, and reading the whole repository index takes
                    // seconds. Give it longer than the others rather than capturing a half-loaded list.
                    if (page is SdkViewModel sdk)
                        PumpUntil(() => !sdk.IsLoading && sdk.Rows.Count > 0, timeoutMs: 60_000);

                    // The AVD list is read off disk plus an adb probe — quick, but still asynchronous.
                    if (page is EmulatorsViewModel emulators)
                        PumpUntil(() => !emulators.IsRefreshing);

                    // Teardown: wait for its inspection only. RefreshAsync is read-only — and nothing in
                    // this renderer may ever touch RunCommand or the service behind it. See the teardown
                    // section of CLAUDE.md.
                    if (page is TeardownViewModel teardown)
                        PumpUntil(() => !teardown.IsRefreshing);

                    Capture(vm, Path.Combine(outDir, $"main_{page.Title.ToLowerInvariant()}.png"));

                    // The Projects detail: pose a selected project so the detail pane renders (and the
                    // "pick a project" hint correctly steps aside). Written to a temp file and loaded, then
                    // removed — the renderer never touches the real settings store or its known-projects list.
                    if (page is ProjectsViewModel projects)
                    {
                        var tempDir = Path.Combine(Path.GetTempPath(), "emuwren-render-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(tempDir);
                        var projectPath = Path.Combine(tempDir, "emuwren.json");
                        try
                        {
                            var project = Core.Projects.Project.Empty("my-first-project").WithEmulator(
                                new Core.Projects.ProjectEmulator("pixel_7_api34", "Pixel 7 · API 34", "pixel_7",
                                    "system-images/android-34/google_apis_playstore/x86_64", "34", "x86_64", true,
                                    new Core.Emulator.AvdHardware(2048, 256, 4, 1080, 2400, 420, "auto", false),
                                    ["system-images/android-34/google_apis_playstore/x86_64", "platforms/android-34"]));
                            Core.Projects.ProjectStore.Write(projectPath, project);

                            projects.Projects.Add(ProjectItemViewModel.Load(projectPath));
                            projects.Selected = projects.Projects[0];
                            Capture(vm, Path.Combine(outDir, "main_projects_detail.png"));

                            // The "define an emulator" form — BeginDefine only sets state, no I/O.
                            projects.BeginDefineCommand.Execute(null);
                            Capture(vm, Path.Combine(outDir, "main_projects_define.png"));
                            projects.CancelDefineCommand.Execute(null);
                        }
                        finally
                        {
                            try { Directory.Delete(tempDir, recursive: true); } catch { /* best-effort */ }
                        }
                    }

                    // A second Teardown frame with the "processes locking your virtual devices" panel
                    // populated. Posed directly with representative holders — an emulator and an IDE — rather
                    // than found on this machine, and the Kill callback is a no-op, so this renders the panel
                    // without ever ending a real process. (The real list comes from the reverse lookup.)
                    if (page is TeardownViewModel locked)
                    {
                        locked.Holders.Add(new TeardownHolderViewModel(
                            new Core.Processes.RunningProcess(31337, "qemu-system-x86_64",
                                @"C:\Users\you\AppData\Local\Android\Sdk\emulator\qemu\windows-x86_64\qemu-system-x86_64.exe"),
                            _ => Task.CompletedTask));
                        locked.Holders.Add(new TeardownHolderViewModel(
                            new Core.Processes.RunningProcess(8420, "studio64",
                                @"C:\Program Files\Android\Android Studio\bin\studio64.exe"),
                            _ => Task.CompletedTask));
                        CaptureScrolledToBottom(vm, Path.Combine(outDir, "main_teardown_locked.png"));
                        locked.Holders.Clear();
                    }

                    // The emulator detail views: the overview (default), its delete confirmation posed
                    // rather than triggered, and the full-content editor.
                    if (page is EmulatorsViewModel detail && detail.Avds.Count > 0)
                    {
                        detail.Selected ??= detail.Avds[0];

                        // The delete confirmation. Posing it (not invoking the command) keeps to the rule
                        // that the renderer sets view-model state, never runs an operation — though here the
                        // command only measures a directory.
                        if (detail.Selected is { } target)
                        {
                            var footprint = Core.Teardown.DiskFootprint.Measure(target.Avd.Directory);
                            detail.DeleteDetail = footprint?.Describe ?? target.Avd.Directory;
                            detail.IsConfirmingDelete = true;
                            Capture(vm, Path.Combine(outDir, "main_emulators_delete.png"));
                            detail.IsConfirmingDelete = false;
                        }

                        // The editor: the top view (hardware fields, Open-config button, Save/Cancel), then
                        // a second frame with the advanced section open, showing schema validation — a bad
                        // value flagged red on a real (bottom-of-the-alphabet, so in frame) key. Mutating a
                        // loaded row, not adding one, so it flows through the search projection the list binds
                        // to. BeginEdit only flips a flag — no I/O.
                        detail.BeginEditCommand.Execute(null);
                        Capture(vm, Path.Combine(outDir, "main_emulators_edit.png"));

                        if (detail.ConfigKeys.FirstOrDefault(e => e.Name == "vm.heapSize") is { } heap)
                            heap.Value = "oops"; // fails its whole-number type → red
                        CaptureEditor(vm, Path.Combine(outDir, "main_emulators_edit_advanced.png"));

                        // The search box, filtered — camelCase/dotted keys matched by words.
                        detail.ConfigSearch = "gpu";
                        CaptureEditor(vm, Path.Combine(outDir, "main_emulators_edit_search.png"));
                        detail.ConfigSearch = "";
                        detail.CancelEditCommand.Execute(null);
                    }

                    // A second SDK frame showing system images: the one category the per-API split exists
                    // for, and the one a flat list can't cope with (311 of the ~600 packages).
                    if (page is SdkViewModel images && images.Rows.Count > 0)
                    {
                        images.SelectedCategory = "system-images";
                        images.Search = "x86_64";
                        Dispatcher.UIThread.RunJobs();
                        Capture(vm, Path.Combine(outDir, "main_sdk_system_images.png"));
                        images.ClearFiltersCommand.Execute(null);
                    }
                }

                RenderChangelog(outDir);
                RenderProgressModal(outDir);
                RenderSetAndroidHomeModal(outDir, services);
                RenderConfirmPathChangeModal(outDir, services);
                RenderRecommendImageModal(outDir, services);
                RenderCreateAvdForm(outDir, services);
                RenderCreateAvdModal(outDir);
                RenderDebugWindow(outDir, services);
                RenderDoctorWindow(outDir, services);
                RenderUpdateButton(outDir, services);
            }
            finally
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
            }

            Console.WriteLine($"rendered to {Path.GetFullPath(outDir)}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"headless render failed: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// The doctor window from Home's "Run doctor". The report is posed from a hand-built plan rather than
    /// this machine's, so no real user paths end up in the capture — and posed in the state the window
    /// exists for: an SDK the CLI reports that differs from the folder Home probes.
    /// </summary>
    static void RenderDoctorWindow(string outDir, AppServices services)
    {
        var env = new Core.Env.EnvironmentReport(@"D:\Android\Sdk", Core.Env.VariableScope.User, true, true, null,
            Core.Env.VariableScope.NotSet, true, null);
        var report = new Core.Doctor.DoctorReport(
        [
            new("cli.installed", "Android CLI", Core.Doctor.CheckState.Ok, "v1.1.17123800, installed at",
                Path: @"C:\Users\you\AppData\Local\Microsoft\WinGet\Packages\Google.AndroidCLI\android.exe"),
            new("env.androidHome", "ANDROID_HOME", Core.Doctor.CheckState.Ok, "Set for you, to:",
                Path: @"D:\Android\Sdk"),
            new("env.platformTools", "platform-tools on your PATH", Core.Doctor.CheckState.Problem,
                "Not on your PATH, so adb won't be found from a terminal."),
            new("java.runtime", "Java runtime", Core.Doctor.CheckState.Ok, "Eclipse Temurin 21.0.13 on your PATH, at:",
                Path: @"C:\Program Files\Eclipse Adoptium\jdk-21.0.13.9-hotspot\bin\java.exe"),
        ],
        Core.Cli.AndroidCliLocation.Missing,
        new Core.Cli.AndroidCliInfo(@"C:\Users\you\AppData\Local\Android\Sdk", "1.1.17123800", "1.1.17123800"),
        env,
        @"C:\Users\you\AppData\Local\Android\Sdk");
        var plan = new Core.Setup.SetupPlan([], report, false)
        {
            Detection = new Core.Setup.SdkDetection(@"D:\Android\Sdk", Core.Setup.SdkRootSource.AndroidHome,
                AdbFound: false, EmulatorFound: false, SystemImageCount: 0),
        };

        var doctor = new DoctorViewModel(services)
        {
            Report = Core.Doctor.DoctorReportText.Format(plan,
            [
                "Emuwren v0.2.2 on Microsoft Windows 10.0.26200",
                "Architecture: X64 (Emuwren running as X64)",
                "Generated 2026-12-08 10:30",
            ]),
        };

        var window = new DoctorWindow { DataContext = doctor };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "doctor_window.png"));
        window.Close();
    }

    /// <summary>The "what's new" window (the post-update popup / About viewer), over the real changelog.</summary>
    static void RenderChangelog(string outDir)
    {
        var markdown = Changelog.ChangelogMarkdown.LoadEmbedded();
        var sections = markdown is null ? [] : ChangelogParser.Parse(markdown);
        var window = new ChangelogWindow("What's new in Emuwren", "Recent releases", sections);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "changelog.png"));
        window.Close();
    }

    /// <summary>
    /// The operation checklist mid-run, with a representative mix of states so every indicator (pending,
    /// running spinner, warning, done) and the live-output box are visible in one frame.
    /// </summary>
    static void RenderProgressModal(string outDir)
    {
        var progress = new OperationProgressViewModel("Installing SDK packages");
        progress.Load(
        [
            new OperationStep("adb", "Stop the adb server"),
            new OperationStep("install", "Install 2 packages"),
            new OperationStep("install:0", "platforms/android-36") { SubStep = true },
            new OperationStep("install:1", "system-images/android-36/google_apis/x86_64") { SubStep = true },
            new OperationStep("refresh", "Refresh the package list"),
        ]);
        progress.Apply(new("adb", OperationStepState.Done) { Detail = "stopped" });
        progress.Apply(new("install", OperationStepState.Running));
        progress.Apply(new("install:0", OperationStepState.Done));
        progress.Apply(new("install:1", OperationStepState.Running));
        foreach (var line in new[]
                 {
                     "Downloading system-images;android-36;google_apis;x86_64",
                     "  [==================>            ] 62%",
                     "Unzipping…",
                 })
            progress.Apply(new("install:1", OperationStepState.Running) { Output = line });

        var window = new OperationProgressWindow { DataContext = progress };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "operation_progress.png"));
        window.Close();
    }

    /// <summary>
    /// The ANDROID_HOME editor modal — the dialog that opens from the Home page's "Set ANDROID_HOME" fix.
    /// The editor state is posed directly (the flag flipped, a sample path filled in) rather than by running
    /// the fix, so nothing touches the real environment — exactly the read-only contract the renderer keeps.
    /// </summary>
    static void RenderSetAndroidHomeModal(string outDir, AppServices services)
    {
        var home = new MainWindowViewModel(services).Pages.OfType<HomeViewModel>().First();

        // Let the ctor's live doctor refresh settle first — it fills AndroidHomeInput from the real machine,
        // and pumping afterwards would overwrite the posed sample (and bake this machine's user path into the
        // committed capture).
        PumpUntil(() => !home.IsRefreshing, timeoutMs: 5_000);

        // Pose the editor open with a representative, machine-independent path. Setting the property directly
        // (rather than BeginEditAndroidHome) avoids raising the dialog-request event and writes nothing.
        home.IsEditingAndroidHome = true;
        home.AndroidHomeInput = @"C:\Users\you\AppData\Local\Android\Sdk";
        home.AndroidHomeHint = "Pre-filled with the SDK path the Android CLI is already using.";
        Dispatcher.UIThread.RunJobs();

        var window = new SetAndroidHomeWindow { DataContext = home };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "set_android_home.png"));
        window.Close();
    }

    /// <summary>
    /// The PATH-change confirmation modal — the dialog that opens from the Home page's "Add to PATH" fix,
    /// with the full user PATH before and after. The state is posed directly with representative,
    /// machine-independent values rather than read from (or written to) the real environment.
    /// </summary>
    static void RenderConfirmPathChangeModal(string outDir, AppServices services)
    {
        var home = new MainWindowViewModel(services).Pages.OfType<HomeViewModel>().First();
        PumpUntil(() => !home.IsRefreshing, timeoutMs: 5_000);

        // Pose a plausible add-to-PATH confirmation. Setting the properties directly (rather than
        // BeginPathChange) avoids raising the dialog-request event and reads nothing off the machine.
        // Setting PathAfter rebuilds the side-by-side diff the dialog renders.
        const string before =
            @"%SystemRoot%\system32;%SystemRoot%;C:\Program Files\Git\cmd;" +
            @"C:\Users\you\.dotnet\tools;C:\Users\you\AppData\Local\Microsoft\WindowsApps;C:\Users\you\bin";
        home.PathChangeHeading = "Add %ANDROID_HOME%\\platform-tools to your user PATH?";
        home.PathBefore = before;
        home.PathAfter = before + @";%ANDROID_HOME%\platform-tools";
        home.IsConfirmingPathChange = true;
        Dispatcher.UIThread.RunJobs();

        var window = new ConfirmPathChangeWindow { DataContext = home };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "confirm_path_change.png"));
        window.Close();

        // The reverse: a remove, so the struck-through "before" side is captured too.
        home.PathChangeHeading = "Remove platform-tools from your user PATH?";
        home.PathBefore = before + @";%ANDROID_HOME%\platform-tools";
        home.PathAfter = before;
        Dispatcher.UIThread.RunJobs();

        var removeWindow = new ConfirmPathChangeWindow { DataContext = home };
        removeWindow.Show();
        Dispatcher.UIThread.RunJobs();
        removeWindow.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "confirm_path_change_remove.png"));
        removeWindow.Close();
    }

    /// <summary>
    /// The "add a system image" picker — the modal the Home page's system-image step opens. Its state is
    /// posed directly (an API level chosen, the packages it would install listed) rather than by running the
    /// step, which would fetch the catalogue over the network. The renderer stays read-only and offline.
    /// </summary>
    static void RenderRecommendImageModal(string outDir, AppServices services)
    {
        var home = new MainWindowViewModel(services).Pages.OfType<HomeViewModel>().First();
        PumpUntil(() => !home.IsRefreshing, timeoutMs: 5_000);

        // The fetching state: a spinner while the catalogue loads, before any option exists.
        home.IsChoosingImage = true;
        home.IsLoadingImages = true;
        var loading = new RecommendSystemImageWindow { DataContext = home };
        loading.Show();
        Dispatcher.UIThread.RunJobs();
        loading.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "recommend_system_image_loading.png"));
        loading.Close();

        // The loaded state: options fetched, a choice made, the packages it would install previewed.
        home.IsLoadingImages = false;
        home.ApiChoices.Add("37.0");
        home.ApiChoices.Add("36");
        home.SelectedApi = "36";
        home.PackagesToInstall.Add("system-images/android-36/google_apis/x86_64");
        home.PackagesToInstall.Add("platforms/android-36");
        home.PackagesToInstall.Add("build-tools/37.0.0");
        Dispatcher.UIThread.RunJobs();

        var window = new RecommendSystemImageWindow { DataContext = home };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "recommend_system_image.png"));
        window.Close();
    }

    /// <summary>
    /// The new-device form itself — the modal that opens from "New device…", with the screen-size preview
    /// alongside the fields. A fresh shell is used deliberately: the shared one has the real
    /// <see cref="MainWindow.ShowCreateAvd"/> wired to its create event, and firing that here would try to
    /// open a live dialog. This renders the window directly from view-model state instead, writing nothing.
    /// </summary>
    static void RenderCreateAvdForm(string outDir, AppServices services)
    {
        var emulators = new MainWindowViewModel(services).Pages.OfType<EmulatorsViewModel>().First();

        // BeginCreate only scans the installed system images off disk — no mutation — and populates the form.
        emulators.BeginCreateCommand.Execute(null);
        PumpUntil(() => !emulators.IsCreating || emulators.Images.Count > 0, timeoutMs: 5_000);

        var window = new CreateAvdWindow { DataContext = emulators };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "create_avd.png"));
        window.Close();
    }

    /// <summary>
    /// Creating an AVD. Emuwren synthesises the device from a chosen form factor and system image, so the
    /// checklist reports what it's writing and then confirms the device it read back off disk.
    /// </summary>
    static void RenderCreateAvdModal(string outDir)
    {
        const string name = "pixel_api36";
        var progress = new OperationProgressViewModel($"Creating an AVD called “{name}”");
        progress.Load(Core.Emulator.EmulatorService.PlanCreate(name));
        progress.Apply(new(Core.Emulator.EmulatorService.StepCreate, OperationStepState.Running));

        foreach (var line in new[]
                 {
                     "Creating “pixel_api36” — Phone · Medium, API 36 · Google Play · x86_64.",
                     "Writing config.ini and the pointer file…",
                 })
            progress.Apply(new(Core.Emulator.EmulatorService.StepCreate, OperationStepState.Running) { Output = line });

        var window = new OperationProgressWindow { DataContext = progress };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "operation_create_avd.png"));
        window.Close();
    }

    /// <summary>
    /// The "Update to v…" call-to-action in the nav, posed with a version so it's visible: a dev or headless
    /// build is never Velopack-installed, so a real check reports "not applicable" and the button hides. The
    /// version is set directly — a read-only pose, nothing is downloaded or applied.
    /// </summary>
    static void RenderUpdateButton(string outDir, AppServices services)
    {
        var vm = new MainWindowViewModel(services);
        if (vm.Pages.OfType<HomeViewModel>().FirstOrDefault() is { } home)
            PumpUntil(() => !home.IsRefreshing && home.Steps.Count > 0);

        vm.AvailableVersion = "0.2.0";
        Capture(vm, Path.Combine(outDir, "update_available.png"));
    }

    static void Capture(MainWindowViewModel vm, string path)
    {
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(path);
        window.Close();
    }

    /// <summary>Capture the main window scrolled to the bottom, so a panel below the fold is in frame.</summary>
    static void CaptureScrolledToBottom(MainWindowViewModel vm, string path)
    {
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        foreach (var scroller in window.GetVisualDescendants().OfType<ScrollViewer>())
            scroller.Offset = scroller.Offset.WithY(scroller.Extent.Height);
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        window.CaptureRenderedFrame()?.Save(path);
        window.Close();
    }

    /// <summary>Capture the editor with its advanced expanders opened, so the config section is visible.</summary>
    static void CaptureEditor(MainWindowViewModel vm, string path)
    {
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        foreach (var expander in window.GetVisualDescendants().OfType<Expander>())
            expander.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        // Scroll to the bottom so the read-only commented-out lines under the config list are in frame.
        foreach (var scroller in window.GetVisualDescendants().OfType<ScrollViewer>())
            scroller.Offset = scroller.Offset.WithY(scroller.Extent.Height);
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        window.CaptureRenderedFrame()?.Save(path);
        window.Close();
    }

    /// <summary>
    /// The per-device debug window, with a representative slice of log and properties posed directly — the
    /// window never starts a real stream in this path, so it touches no adb.
    /// </summary>
    static void RenderDebugWindow(string outDir, AppServices services)
    {
        var debug = new DebugViewModel(services, "emulator-5554", "medium_phone_api36");
        // The real stream is `adb logcat -v time` — "MM-DD HH:mm:ss.mmm L/Tag( pid): message". A spread of
        // levels (plus an unparsed stack frame) shows the colour coding the Debug window applies.
        foreach (var line in new[]
                 {
                     "10-31 09:15:02.114 I/ActivityManager( 1423): Start proc com.android.systemui",
                     "10-31 09:15:02.660 D/WifiService( 1460): setWifiEnabled: true",
                     "10-31 09:15:03.201 V/chatty( 1902): uid=1000 expire 4 lines",
                     "10-31 09:15:03.884 W/BatteryStatsService( 1441): power: 3.7V level: 100",
                     "10-31 09:15:04.007 E/AndroidRuntime( 2210): FATAL EXCEPTION: main",
                     "        at com.android.systemui.Boot.run(Boot.java:42)",
                 })
            debug.Ingest(line);
        foreach (var (k, v) in new[]
                 {
                     ("ro.product.model", "sdk_gphone64_x86_64"),
                     ("ro.build.version.sdk", "36"),
                     ("ro.build.version.release", "16"),
                 })
            debug.DeviceProperties.Add(new DevicePropertyViewModel(k, v));

        var window = new DebugWindow { DataContext = debug };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "debug_window.png"));
        window.Close();
    }

    /// <summary>
    /// Pump the dispatcher until <paramref name="settled"/> holds, so background work a view-model
    /// started can complete. Blocking on its task instead would deadlock — the continuations are
    /// dispatcher jobs, and only this thread runs them.
    /// </summary>
    /// <remarks>Gives up after <paramref name="timeoutMs"/> and captures whatever is on screen: a render
    /// that hangs forever is worse than one showing a half-loaded page.</remarks>
    static void PumpUntil(Func<bool> settled, int timeoutMs = 15_000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!settled() && clock.ElapsedMilliseconds < timeoutMs)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }
}
