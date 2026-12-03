using System.Text.RegularExpressions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The New collection window's last step ("Name and show it") draws the cover preview as a small picture, not a box that fills the
/// window and covers the name and artwork controls. The cover cluster inside it is absolutely positioned to fill its parent, so the
/// parent must be the positioned, fixed-size box; its size does not grow on a phone.
/// </summary>
public sealed class CollectionFlowArtworkPreviewTests
{
    private static readonly string Css = File.ReadAllText(Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "src", "MediaEngine.Web", "Components", "Collections", "CollectionEditorShell.razor.css")));

    private static string Rule(string selector)
    {
        var match = Regex.Match(Css, Regex.Escape(selector) + @"\s*\{(?<body>[^}]*)\}");
        Assert.True(match.Success, $"No rule for {selector}");
        return match.Groups["body"].Value;
    }

    [Fact]
    public void TheCoverPreviewInTheNameStep_IsAPositionedBoxWithAFixedSmallWidthAndTheCoverShape()
    {
        var body = Rule(".collection-flow__stack");

        Assert.Contains("position: relative", body, StringComparison.Ordinal);
        Assert.Matches(@"width:\s*(var\(--collection-flow-cover-width\)|\d{2,3}px)", body);
        Assert.Contains("aspect-ratio: 2 / 3", body, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCoverPreviewInTheNameStep_IsNotLargerThanAThumbnailAtAnyWidth()
    {
        var declared = Regex.Match(Css, @"--collection-flow-cover-width:\s*(?<px>\d+)px");

        Assert.True(declared.Success, "The preview width is one named value.");
        Assert.InRange(int.Parse(declared.Groups["px"].Value), 80, 160);
        Assert.DoesNotContain("min-height: 150px", Rule(".collection-flow__stack"), StringComparison.Ordinal);
    }
}
