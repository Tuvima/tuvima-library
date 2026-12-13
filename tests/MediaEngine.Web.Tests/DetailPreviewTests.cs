using Bunit;
using MediaEngine.Web.Components.Details;

namespace MediaEngine.Web.Tests;

public sealed class DetailPreviewTests : AsyncBunitContext
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectLinkNeverDrawsAnIntermediateCover(bool group)
    {
        var cut = Render<DetailHeroSkeleton>(p => p.Add(c => c.IsGroup, group));
        Assert.Contains("Loading details", cut.Find("[role=status]").TextContent);
        Assert.Empty(cut.FindAll("img, h1, button, a"));
        Assert.NotEmpty(cut.FindAll(".tl-detail-skeleton__title"));
    }
}
