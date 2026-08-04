using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Emuwren.Core.Emulator;

namespace Emuwren.Core.Projects;

/// <summary>
/// A project as stored in an <c>emuwren.json</c> file: a named set of emulators, each with the SDK packages
/// that back it. Authored from devices you already have (by copying them in), committed to a repo, and
/// imported elsewhere to recreate the same set. See <c>docs/projects-plan.md</c>.
/// </summary>
/// <param name="Version">The file format version, so a future reader can tell what it's looking at.</param>
/// <param name="Name">The project id. Becomes the AVD-name prefix, so it's constrained to the characters
/// the AVD tools accept — see <see cref="ProjectNames"/>.</param>
/// <param name="Emulators">The devices this project defines.</param>
public sealed record Project(
    int Version,
    [property: JsonPropertyName("project")] string Name,
    IReadOnlyList<ProjectEmulator> Emulators)
{
    /// <summary>The version <see cref="WithEmulator"/> stamps onto anything it writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>An empty project of the given name, to build onto.</summary>
    public static Project Empty(string name) => new(CurrentVersion, name, []);

    /// <summary>True when an emulator of this logical name is already in the project (case-insensitive).</summary>
    public bool Contains(string emulatorName) =>
        Emulators.Any(e => string.Equals(e.Name, emulatorName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Add <paramref name="emulator"/>, or replace the existing entry of the same logical name in place.
    /// Order is preserved and the version is normalised to <see cref="CurrentVersion"/>.
    /// </summary>
    public Project WithEmulator(ProjectEmulator emulator)
    {
        var list = Emulators.ToList();
        var index = list.FindIndex(e => string.Equals(e.Name, emulator.Name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) list[index] = emulator; else list.Add(emulator);
        return new Project(CurrentVersion, Name, list);
    }

    /// <summary>Remove the emulator of this logical name, if present.</summary>
    public Project WithoutEmulator(string emulatorName)
    {
        var list = Emulators
            .Where(e => !string.Equals(e.Name, emulatorName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new Project(CurrentVersion, Name, list);
    }

    /// <summary>The on-disk AVD name this project's <paramref name="emulator"/> materialises as.</summary>
    public string PhysicalName(ProjectEmulator emulator) => ProjectNames.PhysicalName(Name, emulator.Name);
}

/// <summary>
/// One virtual device in a project: enough to recreate the AVD (identity + hardware) plus the SDK package
/// paths it needs installed first. The hardware is the same <see cref="AvdHardware"/> the editor works with.
/// </summary>
/// <param name="Name">The <b>logical</b> name, unique within the project. Not the on-disk AVD name — that's
/// <c>&lt;project&gt;_&lt;name&gt;</c>, always derived (see <see cref="ProjectNames.PhysicalName"/>).</param>
/// <param name="DisplayName">The friendly name, e.g. "Pixel 7 · API 34".</param>
/// <param name="Device">The device profile it was built on (<c>hw.device.name</c>), or null.</param>
/// <param name="SystemImage">The system image package path it boots, e.g.
/// <c>system-images/android-34/google_apis_playstore/x86_64</c>.</param>
/// <param name="Api">The API level as a label — <c>34</c>, or a codename like <c>CANARY</c>.</param>
/// <param name="Abi">The ABI, e.g. <c>x86_64</c>.</param>
/// <param name="PlayStore">Whether it's a Play-enabled image (no root).</param>
/// <param name="Hardware">RAM, cores, screen, GPU and cold-boot — the editable config.ini subset.</param>
/// <param name="Packages">The SDK packages to install to make it work: the system image and its platform.</param>
public sealed record ProjectEmulator(
    string Name,
    string DisplayName,
    string? Device,
    string? SystemImage,
    string? Api,
    string? Abi,
    bool PlayStore,
    AvdHardware Hardware,
    IReadOnlyList<string> Packages);

/// <summary>
/// The rules for project ids and logical emulator names, and the one place the <c>&lt;project&gt;_&lt;name&gt;</c>
/// prefix is formed. Both parts must be AVD-safe because the physical name is fed straight to the tools —
/// same character set as <see cref="AvdBlueprint"/>.
/// </summary>
public static partial class ProjectNames
{
    /// <summary>Letters, digits, dot, underscore, hyphen — the characters the AVD tools accept in a name.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex Allowed();

    /// <summary>Whether <paramref name="value"/> is usable as a project id or a logical emulator name.</summary>
    public static bool IsValid(string? value) => value is { Length: > 0 } && Allowed().IsMatch(value);

    /// <summary>
    /// Throw a user-facing <see cref="ArgumentException"/> if <paramref name="value"/> can't be a project
    /// name (it becomes an AVD-name prefix, so the constraint is the tools', not ours).
    /// </summary>
    public static void ValidateProjectName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Give the project a name.");
        if (!IsValid(value))
            throw new ArgumentException(
                $"“{value}” can't be a project name — use only letters, digits, dots, underscores and hyphens.");
    }

    /// <summary>The on-disk AVD name for an emulator: <c>&lt;project&gt;_&lt;name&gt;</c>.</summary>
    public static string PhysicalName(string projectName, string emulatorName) => $"{projectName}_{emulatorName}";
}
