using Emuwren.App.Controls;

namespace Emuwren.Tests.App;

/// <summary>
/// The zero-width-space trick that lets a long path wrap at any character. The display string is what the
/// layout sees; the clipboard must get the original path back, without invisible junk that would break a paste.
/// </summary>
public class CharWrapTextBlockTests
{
    const char Zwsp = '\u200B';

    [Fact]
    public void InsertsABreakOpportunityAfterEveryCharacter()
    {
        Assert.Equal($"a{Zwsp}b{Zwsp}c{Zwsp}", CharWrapTextBlock.InsertBreakOpportunities("abc"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void LeavesNothingToDoForEmptyInput(string? input)
    {
        Assert.Equal(input, CharWrapTextBlock.InsertBreakOpportunities(input));
    }

    [Fact]
    public void RemoveIsTheInverseOfInsert_SoCopyGivesBackTheRealPath()
    {
        const string path = @"C:\Users\JonHowell\AppData\Local\Microsoft\WinGet\Packages\android.exe";

        var display = CharWrapTextBlock.InsertBreakOpportunities(path)!;

        Assert.Contains(Zwsp, display);
        Assert.Equal(path, CharWrapTextBlock.RemoveBreakOpportunities(display));
    }

    [Fact]
    public void RemoveHandlesAPartialSelection()
    {
        // A user drags out only the middle of the wrapped path; the zero-width spaces still come away clean.
        var display = CharWrapTextBlock.InsertBreakOpportunities(@"C:\Program Files\x")!;
        var middle = display.Substring(3, 10); // an arbitrary slice, zero-width spaces and all

        Assert.DoesNotContain(Zwsp, CharWrapTextBlock.RemoveBreakOpportunities(middle));
    }
}
