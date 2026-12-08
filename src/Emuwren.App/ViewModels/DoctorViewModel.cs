using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emuwren.Core.Doctor;

namespace Emuwren.App.ViewModels;

/// <summary>
/// The doctor report in a window of its own — the same text <c>emuwren doctor</c> prints, for when a
/// terminal isn't to hand (an installed <c>emuwren.exe</c> is a windowed app and isn't on the <c>PATH</c>).
/// Read-only, like the headless verb: it runs the setup checks and nothing else.
/// </summary>
public partial class DoctorViewModel : ObservableObject
{
    readonly AppServices _services;

    public DoctorViewModel(AppServices services) => _services = services;

    /// <summary>The report, or a placeholder while it runs.</summary>
    [ObservableProperty] private string _report = "Running the checks…";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(CopyCommand))]
    private bool _isRunning;

    /// <summary>A short status line under the report — "Copied", or what went wrong.</summary>
    [ObservableProperty] private string _status = "";

    /// <summary>Puts text on the clipboard. Supplied by the window, which owns the clipboard.</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }

    bool CanRun => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        IsRunning = true;
        Status = "";
        try
        {
            var plan = await AppServices.RunAsync(() => _services.Setup.Run());
            Report = DoctorReportText.Format(plan, Preamble());
        }
        catch (Exception ex)
        {
            Report = "";
            Status = $"Couldn't run the checks: {ex.Message}";
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CopyAsync()
    {
        if (CopyToClipboard is null || Report.Length == 0) return;
        try
        {
            await CopyToClipboard(Report);
            Status = "Copied to the clipboard.";
        }
        catch (Exception ex)
        {
            Status = $"Couldn't copy it: {ex.Message}";
        }
    }

    /// <summary>
    /// The app version and machine, which Core can't know. The architecture line matters: Emuwren is x64-only,
    /// and on an ARM64 PC it runs emulated while the CLI fetches host-specific packages.
    /// </summary>
    public static IReadOnlyList<string> Preamble() =>
    [
        $"Emuwren v{AboutViewModel.Current} on {RuntimeInformation.OSDescription}",
        $"Architecture: {RuntimeInformation.OSArchitecture} (Emuwren running as {RuntimeInformation.ProcessArchitecture})",
        $"Generated {DateTime.Now:yyyy-MM-dd HH:mm}",
    ];
}
