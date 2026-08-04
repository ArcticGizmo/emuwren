using Emuwren.Core.Emulator;

namespace Emuwren.Core.Projects;

/// <summary>Whether a package the project needs is already installed.</summary>
public enum PackageStatus { Installed, Missing }

/// <summary>What importing a project emulator would do to the machine.</summary>
public enum EmulatorStatus
{
    /// <summary>No AVD of the expected name exists — import creates it.</summary>
    Create,
    /// <summary>An AVD of the expected name exists and matches the recipe — nothing to do.</summary>
    Matches,
    /// <summary>An AVD of the expected name exists but differs — flagged for review, never overwritten.</summary>
    Differs,
}

/// <summary>One package in the plan, and whether it needs installing.</summary>
public sealed record PackagePlan(string Path, PackageStatus Status);

/// <summary>One emulator in the plan: what it would become, and how it differs if it already exists.</summary>
public sealed record EmulatorPlan(ProjectEmulator Emulator, string PhysicalName, EmulatorStatus Status, string? Difference);

/// <summary>
/// The result of reconciling a project against the machine: the packages it needs (each installed or
/// missing) and its emulators (each to create, already matching, or divergent). Import acts on the
/// <see cref="PackagesToInstall"/> and <see cref="ToCreate"/> only — a divergent device is reported, never
/// touched.
/// </summary>
public sealed record ReconcilePlan(IReadOnlyList<PackagePlan> Packages, IReadOnlyList<EmulatorPlan> Emulators)
{
    public IReadOnlyList<string> PackagesToInstall =>
        Packages.Where(p => p.Status == PackageStatus.Missing).Select(p => p.Path).ToList();

    public IReadOnlyList<EmulatorPlan> ToCreate =>
        Emulators.Where(e => e.Status == EmulatorStatus.Create).ToList();

    public IReadOnlyList<EmulatorPlan> Divergent =>
        Emulators.Where(e => e.Status == EmulatorStatus.Differs).ToList();

    public int MatchCount => Emulators.Count(e => e.Status == EmulatorStatus.Matches);

    /// <summary>True when importing would actually do something (install a package or create a device).</summary>
    public bool HasWork => PackagesToInstall.Count > 0 || ToCreate.Count > 0;
}

/// <summary>
/// Works out the difference between a project and the machine — the "make my machine match this project,
/// safely" calculation behind import. Pure: it's handed the machine's state (installed packages, existing
/// AVDs) rather than reading disk, so it's trivially testable and the caller controls what "installed" means.
/// </summary>
public static class ProjectReconciler
{
    public static ReconcilePlan Plan(
        Project project,
        IReadOnlySet<string> installedPackages,
        IReadOnlyList<AvdInfo> existingAvds)
    {
        // One row per distinct package across all the project's emulators, in first-seen order.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new List<PackagePlan>();
        foreach (var emulator in project.Emulators)
            foreach (var package in emulator.Packages)
                if (seen.Add(package))
                    packages.Add(new PackagePlan(package,
                        installedPackages.Contains(package) ? PackageStatus.Installed : PackageStatus.Missing));

        var byName = existingAvds
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var emulators = new List<EmulatorPlan>();
        foreach (var emulator in project.Emulators)
        {
            var physical = project.PhysicalName(emulator);
            if (!byName.TryGetValue(physical, out var existing))
            {
                emulators.Add(new EmulatorPlan(emulator, physical, EmulatorStatus.Create, null));
                continue;
            }

            var difference = Difference(emulator, existing);
            emulators.Add(new EmulatorPlan(
                emulator, physical,
                difference is null ? EmulatorStatus.Matches : EmulatorStatus.Differs,
                difference));
        }

        return new ReconcilePlan(packages, emulators);
    }

    /// <summary>
    /// A short description of how an existing AVD departs from the recipe, or null if it satisfies it. The
    /// recipe is a spec, so only the fields it actually pins are checked — an unspecified value is not a
    /// constraint, and won't be reported as a difference.
    /// </summary>
    static string? Difference(ProjectEmulator recipe, AvdInfo actual)
    {
        var diffs = new List<string>();

        var wantImage = SystemImage.FromPath(recipe.SystemImage)?.Path;
        var haveImage = SystemImage.FromPath(actual.SystemImage)?.Path;
        if (wantImage is not null && !string.Equals(wantImage, haveImage, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"image {haveImage ?? "?"} ≠ {wantImage}");

        AddInt(diffs, "RAM", recipe.Hardware.RamMb, actual.Hardware.RamMb);
        AddInt(diffs, "heap", recipe.Hardware.HeapMb, actual.Hardware.HeapMb);
        AddInt(diffs, "cores", recipe.Hardware.Cores, actual.Hardware.Cores);
        AddInt(diffs, "width", recipe.Hardware.ScreenWidth, actual.Hardware.ScreenWidth);
        AddInt(diffs, "height", recipe.Hardware.ScreenHeight, actual.Hardware.ScreenHeight);
        AddInt(diffs, "density", recipe.Hardware.Density, actual.Hardware.Density);

        if (recipe.Hardware.GpuMode is { Length: > 0 } gpu
            && !string.Equals(gpu, actual.Hardware.GpuMode, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"GPU {actual.Hardware.GpuMode ?? "?"} ≠ {gpu}");

        if (recipe.Hardware.ColdBoot != actual.Hardware.ColdBoot)
            diffs.Add($"cold-boot {actual.Hardware.ColdBoot} ≠ {recipe.Hardware.ColdBoot}");

        return diffs.Count == 0 ? null : string.Join(", ", diffs);
    }

    static void AddInt(List<string> diffs, string label, int? want, int? have)
    {
        if (want is { } w && w != have)
            diffs.Add($"{label} {(have?.ToString() ?? "?")} ≠ {w}");
    }
}
