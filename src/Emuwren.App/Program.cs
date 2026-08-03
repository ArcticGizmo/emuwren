using System.Linq;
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

        // `emuwren teardown-status` prints what the Teardown page would offer, and nothing else.
        //
        // READ-ONLY BY CONSTRUCTION, and it must stay that way: it calls TeardownService.Inspect and has
        // no path to Execute. This is the ONLY teardown-related headless entry point that may exist —
        // there is deliberately no `emuwren teardown` verb, because a headless way to *run* teardown is
        // exactly how it would get run by accident, from a script or a test. See CLAUDE.md.
        if (args.Length > 0 && args[0] == "teardown-status")
            return TeardownStatus();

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
        // The installed-JDK list uses "•" and "—"; without this the default console codepage prints them as
        // mojibake. Guarded because a redirected/closed stdout can refuse the change.
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { }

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
            if (check.Path is { Length: > 0 } path)
                Console.WriteLine($"       {path}");
            if (check.Bullets is { Count: > 0 } bullets)
                foreach (var bullet in bullets)
                    Console.WriteLine($"       {bullet}");
        }

        Console.WriteLine();
        Console.WriteLine(report.AllClear ? "Everything's set up." : $"{report.ProblemCount} problem(s).");
        return report.ProblemCount;
    }

    /// <summary>
    /// Print what teardown would find, without doing any of it. Exit code is the number of actions that
    /// have something to undo, so a script can tell "already clean" from "still set up".
    /// </summary>
    /// <remarks>
    /// Inspection only. Adding an execute path here would defeat the point of keeping teardown
    /// click-only — don't.
    /// </remarks>
    static int TeardownStatus()
    {
        var items = new AppServices().Teardown.Inspect();

        foreach (var item in items)
        {
            var mark = item switch
            {
                { Available: true, Irreversible: true } => "[DESTRUCTIVE]",
                { Available: true } => "[available   ]",
                { AlreadyDone: true } => "[done        ]",
                _ => "[blocked     ]",
            };
            Console.WriteLine($"{mark} {item.Title}");
            Console.WriteLine($"                {item.Detail}");
            if (item.Blocker is { Length: > 0 } blocker)
                Console.WriteLine($"                blocked: {blocker}");
        }

        var available = items.Count(i => i.Available);
        Console.WriteLine();
        Console.WriteLine(available == 0
            ? "Nothing to tear down."
            : $"{available} action(s) have something to undo. Run them from the Teardown page — by hand.");
        return available;
    }
}
