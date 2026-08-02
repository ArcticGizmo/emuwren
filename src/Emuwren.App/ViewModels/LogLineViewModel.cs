using System;
using Emuwren.Core.Emulator;

namespace Emuwren.App.ViewModels;

/// <summary>
/// One logcat line, dressed for display: the timestamp in ISO order and the one-line text the log viewer
/// shows. Wraps the parsed <see cref="LogcatLine"/> so the formatting lives in one place.
/// </summary>
public sealed class LogLineViewModel(LogcatLine line)
{
    public LogcatLine Line { get; } = line;

    /// <summary>True when the line matched logcat's <c>-v time</c> shape; false for stack frames and banners.</summary>
    public bool IsParsed => Line.Timestamp.Length > 0;

    /// <summary>Timestamp in ISO-8601 order. logcat omits the year, so it comes from the local clock.</summary>
    public string Iso => Line.ToIso(DateTime.Now.Year);

    /// <summary>
    /// The one-line text shown for this entry: <c>iso · level/tag · pid · ": " · message</c> for a parsed
    /// line, or the raw text verbatim for a stack frame or banner.
    /// </summary>
    public string Display => IsParsed
        ? $"{Iso} {Line.LevelLetter}/{Line.Tag}{Pid}: {Line.Message}"
        : Line.Raw;

    string Pid => Line.Pid is { Length: > 0 } pid ? $"({pid})" : "";
}
