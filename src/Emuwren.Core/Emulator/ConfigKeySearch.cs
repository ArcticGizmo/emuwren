using System.Text;

namespace Emuwren.Core.Emulator;

/// <summary>
/// Fuzzy matching for the advanced config editor's search box. A key and its description are broken into
/// words — on camelCase humps, dots, dashes and underscores — so <c>softwareKeyName</c> (and its
/// description) becomes "software key name". Every whitespace-separated word of the query must appear, so
/// "software name" and "software key name" both match <c>softwareKeyName</c>, and "gpu mode" matches
/// <c>hw.gpu.mode</c>.
/// </summary>
public static class ConfigKeySearch
{
    /// <summary>True if <paramref name="query"/> matches the key or its description. Blank query matches all.</summary>
    public static bool Matches(string name, string? description, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;

        var haystack = Normalize(name) + " " + Normalize(description ?? "");

        foreach (var term in Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!haystack.Contains(term, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>Lower-case, space-separated words, splitting camelCase humps and <c>. _ -</c> separators.</summary>
    static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '.' or '_' or '-' or ' ')
            {
                sb.Append(' ');
                continue;
            }

            // A hump: an upper-case letter after a lower-case one (aB → a B), or the last capital of a run
            // before a lower-case one (HTTPServer → HTTP Server).
            var hump = i > 0 && char.IsUpper(c)
                       && (char.IsLower(text[i - 1])
                           || (i + 1 < text.Length && char.IsLower(text[i + 1]) && char.IsUpper(text[i - 1])));
            if (hump) sb.Append(' ');

            sb.Append(char.ToLowerInvariant(c));
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
