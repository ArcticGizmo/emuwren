namespace Emuwren.Core.Teardown;

/// <summary>
/// A directory that teardown might delete, with how much is in it.
/// </summary>
/// <remarks>
/// The size is the point. "Delete the SDK directory" is a very different decision at 200 MB and at 8 GB, and
/// the user is about to agree to it on the strength of one line of text — so that line says how big it is.
/// </remarks>
/// <param name="Path">The directory.</param>
/// <param name="Bytes">Total size of everything under it, or 0 if it couldn't be measured.</param>
public sealed record DiskFootprint(string Path, long Bytes)
{
    /// <summary>e.g. "7.8 GB". Deliberately coarse — this is for a sentence, not a report.</summary>
    public string SizeText => Bytes switch
    {
        >= 1L << 30 => $"{Bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{Bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{Bytes / (double)(1L << 10):0.#} KB",
        _ => $"{Bytes} bytes",
    };

    /// <summary>"C:\… (7.8 GB)".</summary>
    public string Describe => $"{Path} ({SizeText})";

    /// <summary>
    /// Measure <paramref name="path"/>, or null if it isn't there. Unreadable subtrees are skipped rather
    /// than throwing: an approximate size is far more useful than refusing to show one.
    /// </summary>
    public static DiskFootprint? Measure(string path)
    {
        if (!Directory.Exists(path)) return null;

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,   // don't follow junctions and double-count
            }))
            {
                try { total += new FileInfo(file).Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return new DiskFootprint(path, total);
    }

    /// <summary>Measure several paths, keeping only the ones that exist.</summary>
    public static IReadOnlyList<DiskFootprint> MeasureAll(IEnumerable<string> paths)
        => paths.Select(Measure).OfType<DiskFootprint>().ToArray();
}
