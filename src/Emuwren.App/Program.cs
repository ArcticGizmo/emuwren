using Avalonia;
using Emuwren.App.Rendering;
using Velopack;

namespace Emuwren.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack install/update lifecycle hook — must run before anything else. No-op unless
        // launched with the special --veloapp-* hook args (i.e. during install/update). `vpk pack`
        // verifies this is the first call in Main, so it must stay first.
        VelopackApp.Build().Run();

        // `emuwren render <dir>` dumps the main views to PNG (headless) for visual verification.
        if (args.Length > 0 && args[0] == "render")
            return HeadlessRenderer.RenderAll(args.Length > 1 ? args[1] : ".");

        // `emuwren check-update` runs the notify-only update check and prints the result — a headless
        // probe of the same path the UI uses on launch (honours EMUWREN_UPDATE_FEED).
        if (args.Length > 0 && args[0] == "check-update")
        {
            var notice = Updates.UpdateChecker.CheckAsync().GetAwaiter().GetResult();
            Console.WriteLine(notice ?? "up to date (or not installed via Velopack)");
            return 0;
        }

        // `emuwren doctor` prints the same setup checks Home shows, without a window. The quickest way
        // to see what Emuwren thinks of a machine, and the only way to check it over a remote shell.
        // Read-only: it never writes to the environment.
        if (args.Length > 0 && args[0] == "doctor")
            return Doctor();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    /// <summary>
    /// Print every setup check. Exit code is the number of outright problems, so this is usable as a
    /// gate in a script (warnings don't count — they're informational by definition).
    /// </summary>
    static int Doctor()
    {
        var report = new AppServices().Doctor.Run();

        foreach (var check in report.Checks)
        {
            var mark = check.State switch
            {
                Core.Doctor.CheckState.Ok => "[ ok ]",
                Core.Doctor.CheckState.Warning => "[warn]",
                _ => "[FAIL]",
            };
            Console.WriteLine($"{mark} {check.Title}");
            Console.WriteLine($"       {check.Detail}");
        }

        Console.WriteLine();
        Console.WriteLine(report.AllClear ? "Everything's set up." : $"{report.ProblemCount} problem(s).");
        return report.ProblemCount;
    }
}
