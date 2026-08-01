using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace Emuwren.App.Controls;

/// <summary>
/// A <see cref="SelectableTextBlock"/> that wraps at <em>any</em> character, not just at the
/// word boundaries Avalonia's <c>TextWrapping="Wrap"</c> prefers.
///
/// Long file-system paths are the reason this exists. Under plain <c>Wrap</c>, a path like
/// <c>C:\Users\…\android.exe</c> has exactly one break opportunity — the drive colon — so Avalonia
/// strands <c>C:</c> alone on the first line and lets the rest overflow. Avalonia 12 has no
/// character-wrap <see cref="Avalonia.Media.TextWrapping"/> mode, so we manufacture a break
/// opportunity after every character with a zero-width space (U+200B). The layout then fills each
/// line to its edge.
///
/// The catch is that these are meant to be <em>copied</em>. So we intercept
/// <see cref="SelectableTextBlock.CopyingToClipboard"/> and strip the zero-width spaces back out,
/// putting a real, pasteable path on the clipboard rather than one riddled with invisible junk.
/// </summary>
public sealed class CharWrapTextBlock : SelectableTextBlock
{
    private const char ZeroWidthSpace = '\u200B';

    /// <summary>The real text. Bind this instead of <see cref="TextBlock.Text"/>.</summary>
    public static readonly StyledProperty<string?> SourceProperty =
        AvaloniaProperty.Register<CharWrapTextBlock, string?>(nameof(Source));

    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public CharWrapTextBlock()
    {
        AddHandler(CopyingToClipboardEvent, OnCopyingToClipboard);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            Text = InsertBreakOpportunities(Source);
        }
    }

    /// <summary>Insert a zero-width space after every character so wrapping can happen anywhere.</summary>
    public static string? InsertBreakOpportunities(string? source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return source;
        }

        var sb = new StringBuilder(source.Length * 2);
        foreach (var c in source)
        {
            sb.Append(c);
            sb.Append(ZeroWidthSpace);
        }

        return sb.ToString();
    }

    /// <summary>The inverse of <see cref="InsertBreakOpportunities"/>: strip the zero-width spaces back out.</summary>
    public static string RemoveBreakOpportunities(string text) =>
        text.Replace(ZeroWidthSpace.ToString(), string.Empty);

    private async void OnCopyingToClipboard(object? sender, RoutedEventArgs e)
    {
        // SelectedText carries the zero-width spaces we injected; hand the clipboard the clean text.
        var selected = SelectedText;
        if (string.IsNullOrEmpty(selected))
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        // Take over the copy: the base handler would otherwise put the zero-width spaces on the clipboard.
        e.Handled = true;
        await clipboard.SetTextAsync(RemoveBreakOpportunities(selected));
    }
}
