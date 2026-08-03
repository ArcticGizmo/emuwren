using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Emuwren.Core.Processes;

/// <summary>
/// The Windows Restart Manager, used for one thing: "which processes hold a handle to these files?" This is
/// the reverse of the image-location heuristic in <see cref="ProcessInspector.UnderAnyOf"/> — it names the
/// <i>actual</i> holder of a locked file, whatever and wherever it is, which is what turns an inscrutable
/// "Access to the path 'pstore.bin' is denied" into "Android Studio is holding it".
/// </summary>
/// <remarks>
/// The same API behind the shell's "This file is open in another program" dialog. No elevation is needed for
/// files the user can already reach; a holder running elevated or as another user still comes back with its
/// PID, just possibly without a friendly name. Kept deliberately small and free of policy — it reports, and
/// leaves every decision about what to do with a holder to the caller.
/// </remarks>
[SupportedOSPlatform("windows")]
static class RestartManager
{
    /// <summary>Processes holding a handle to any of <paramref name="filePaths"/>. System and critical
    /// processes are filtered out — they must never surface in something that offers to end them.</summary>
    public static IReadOnlyList<RunningProcess> WhoIsLocking(string[] filePaths)
    {
        // The session key is a caller-allocated buffer the API fills; CCH_RM_SESSION_KEY + 1 wide chars.
        var key = new string('\0', CCH_RM_SESSION_KEY + 1);
        if (RmStartSession(out var session, 0, key) != 0) return [];

        try
        {
            if (RmRegisterResources(session, (uint)filePaths.Length, filePaths, 0, null, 0, null) != 0)
                return [];

            // Two-call pattern: ask how many are needed, size the array, then fetch. Loop because the count
            // can grow between the two calls if something opens the file in the gap.
            uint needed = 0, have = 0, rebootReasons = 0;
            var result = new List<RunningProcess>();

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var rc = RmGetList(session, out needed, ref have, have == 0 ? null : new RM_PROCESS_INFO[have],
                    ref rebootReasons);

                if (rc == ERROR_MORE_DATA || (rc == 0 && needed > have))
                {
                    have = needed;
                    var infos = new RM_PROCESS_INFO[have];
                    rc = RmGetList(session, out needed, ref have, infos, ref rebootReasons);
                    if (rc != 0) continue;

                    for (var i = 0; i < have; i++)
                        if (ToRunningProcess(infos[i]) is { } holder)
                            result.Add(holder);
                    return Dedupe(result);
                }

                if (rc == 0) return Dedupe(result);
            }

            return Dedupe(result);
        }
        finally
        {
            RmEndSession(session);
        }
    }

    static RunningProcess? ToRunningProcess(RM_PROCESS_INFO info)
    {
        var id = info.Process.dwProcessId;

        // Never offer to kill the system idle process, the kernel, or anything the Restart Manager flags as
        // critical — ending those takes the machine with them.
        if (id <= 4 || info.ApplicationType == RM_APP_TYPE.RmCritical) return null;

        // Prefer the process's own image name when it's readable; fall back to the Restart Manager's app
        // name (e.g. "Android Studio") when it isn't — which is exactly the elevated/other-user case.
        string name = info.strAppName;
        string? path = null;
        try
        {
            using var process = Process.GetProcessById(id);
            name = process.ProcessName;
            try { path = process.MainModule?.FileName; } catch { /* elevated/other user — name is enough */ }
        }
        catch { /* already gone, or unreadable — the Restart Manager's app name stands */ }

        return new RunningProcess(id, string.IsNullOrWhiteSpace(name) ? $"pid {id}" : name, path);
    }

    static IReadOnlyList<RunningProcess> Dedupe(List<RunningProcess> holders)
        => holders.GroupBy(h => h.Id).Select(g => g.First()).ToArray();

    // --- P/Invoke ---

    const int CCH_RM_SESSION_KEY = 32;
    const int CCH_RM_MAX_APP_NAME = 255;
    const int CCH_RM_MAX_SVC_NAME = 63;
    const int ERROR_MORE_DATA = 234;

    enum RM_APP_TYPE
    {
        RmUnknownApp = 0,
        RmMainWindow = 1,
        RmOtherWindow = 2,
        RmService = 3,
        RmExplorer = 4,
        RmConsole = 5,
        RmCritical = 1000,
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_APP_NAME + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_SVC_NAME + 1)]
        public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[]? rgsFilenames,
        uint nApplications, RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint pSessionHandle);
}
