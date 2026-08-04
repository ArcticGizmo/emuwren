using System.Text.Json;
using System.Text.Json.Serialization;
using Emuwren.Core.Store;

namespace Emuwren.Core.Projects;

/// <summary>
/// Reads and writes <c>emuwren.json</c> project files. Uses the shared atomic write (temp file + move) so an
/// interrupted export never truncates a project file, but with its own camelCase, null-omitting options —
/// the file is a hand-readable manifest that gets committed to a repo, unlike the internal settings store.
/// </summary>
public static class ProjectStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Read a project, or null when the file is missing, isn't valid JSON, or has no project name. A file
    /// that parses but lists no emulators comes back with an empty list rather than null, so callers never
    /// trip over a null collection.
    /// </summary>
    public static Project? Read(string path)
    {
        var project = JsonFile.Read<Project>(path, Options);
        if (project is null || string.IsNullOrWhiteSpace(project.Name)) return null;
        return project.Emulators is null ? project with { Emulators = [] } : project;
    }

    /// <summary>Write a project, creating the directory if need be.</summary>
    public static void Write(string path, Project project) => JsonFile.Write(path, project, Options);
}
