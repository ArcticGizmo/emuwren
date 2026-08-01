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
                        PumpUntil(() => !home.IsRefreshing && home.Checks.Count > 0);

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

                    // The other two emulator tabs, which is where most of this page lives.
                    if (page is EmulatorsViewModel tabbed && tabbed.Avds.Count > 0)
                    {
                        CaptureTab(vm, 1, Path.Combine(outDir, "main_emulators_run.png"));
                        CaptureTab(vm, 2, Path.Combine(outDir, "main_emulators_debug.png"));

                        // The delete confirmation, posed rather than triggered. Invoking the command
                        // would be harmless (it only measures) but the rule stands: the renderer sets
                        // view-model state, it never runs an operation to make a page look interesting.
                        tabbed.Selected ??= tabbed.Avds[0];
                        if (tabbed.Selected is { } target)
                        {
                            var footprint = Core.Teardown.DiskFootprint.Measure(target.Avd.Directory);
                            tabbed.DeleteDetail = footprint?.Describe ?? target.Avd.Directory;
                            tabbed.IsConfirmingDelete = true;
                            CaptureTab(vm, 1, Path.Combine(outDir, "main_emulators_delete.png"));
                            tabbed.IsConfirmingDelete = false;
                        }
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
                RenderCreateAvdForm(outDir, services);
                RenderCreateAvdModal(outDir);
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

    static void Capture(MainWindowViewModel vm, string path)
    {
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(path);
        window.Close();
    }

    /// <summary>
    /// Capture a page whose detail pane is a <c>TabControl</c>, with tab <paramref name="index"/> selected.
    /// The tabs are found by walking the visual tree rather than driven from the view-model, because which
    /// tab is showing is view state and the view-model rightly knows nothing about it.
    /// </summary>
    static void CaptureTab(MainWindowViewModel vm, int index, string path)
    {
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        if (window.GetVisualDescendants().OfType<TabControl>().FirstOrDefault() is { } tabs
            && index < tabs.ItemCount)
        {
            tabs.SelectedIndex = index;
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Save(path);
        }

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
