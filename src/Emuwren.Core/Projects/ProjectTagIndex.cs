namespace Emuwren.Core.Projects;

/// <summary>
/// Answers "which project(s) does this AVD belong to?" for the Emulators list. The tag is <b>derived</b>,
/// not stored: a device belongs to a project when its name is one the project expects
/// (<c>&lt;project&gt;_&lt;name&gt;</c>). Build the index once from the known projects, then look each AVD up
/// by name. A device claimed by two projects lists both.
/// </summary>
public static class ProjectTagIndex
{
    /// <summary>Map each expected physical AVD name to the project name(s) that expect it.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Build(IEnumerable<Project> projects)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
            foreach (var emulator in project.Emulators)
            {
                var key = project.PhysicalName(emulator);
                if (!map.TryGetValue(key, out var names)) map[key] = names = [];
                if (!names.Contains(project.Name)) names.Add(project.Name);
            }

        return map.ToDictionary(
            kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The project names an AVD of this name belongs to — empty if none.</summary>
    public static IReadOnlyList<string> For(
        IReadOnlyDictionary<string, IReadOnlyList<string>> index, string avdName)
        => index.TryGetValue(avdName, out var names) ? names : [];
}
