using MediaEngine.Application.Artwork;
using MediaEngine.Domain.Entities;
using SkiaSharp;
using static MediaEngine.Application.Artwork.HeroTitleDetector;

namespace MediaEngine.Application.Tests;

public sealed class HeroTitleDetectorTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(10, false)]
    [InlineData(-10, false)]
    public void ShapeMatcher_FindsOffsetLogo(int angle, bool obscure)
    {
        using var logo = new SKBitmap(80, 24);
        logo.Erase(SKColors.Transparent);
        using var paint = new SKPaint { Color = SKColors.White };
        using (var canvas = new SKCanvas(logo))
        {
            for (int x = 0; x < 80; x += 16)
            {
                canvas.DrawRect(x, 0, 4, 24, paint);
                canvas.DrawRect(x + 12, 0, 4, 24, paint);
                canvas.DrawRect(x, x % 3 * 10, 16, 4, paint);
            }
        }
        using var image = new SKBitmap(192, 108);
        image.Erase(SKColors.Black);
        using (var canvas = new SKCanvas(image))
        {
            canvas.Translate(68, 38);
            canvas.RotateDegrees(angle);
            canvas.DrawBitmap(logo, -40, -12, SKSamplingOptions.Default);
            if (obscure)
            {
                paint.Color = SKColors.Black;
                canvas.DrawRect(-40, -12, 10, 24, paint);
            }
        }
        var result = MatchLogo(image, logo, default);
        Assert.NotNull(result);
        Assert.InRange(result.Value.CenterX, .32, .39);
        Assert.InRange(result.Value.CenterY, .31, .39);
    }

    [Fact]
    public void ThinCaption_DoesNotWinOverSplitTitle()
    {
        var caption = new Region(.2, .1, .6, .025, .98);
        var first = new Region(.1, .4, .3, .06, .98);
        var second = new Region(.5, .4, .3, .06, .98);
        var result = Choose([first, second, caption], [caption], null, new byte[FineWidth * FineHeight * 4]);
        Assert.NotNull(result);
        Assert.Equal(.7, result.Value.Width, 5);
        Assert.Equal(.4, result.Value.Y);
    }

    [Fact]
    public void Regions_KeepSeparatedTextAndNormalizeAgainstOriginalFrame()
    {
        var map = new byte[100 * 50];
        for (int y = 10; y < 15; y++)
        {
            Array.Fill(map, (byte)255, y * 100 + 20, 40);
            Array.Fill(map, (byte)255, y * 100 + 72, 10);
        }
        map[0] = 220;
        var boxes = Regions(map, 100, 50);
        Assert.Equal(2, boxes.Count);
        Assert.Equal(new Region(.2, .2, .4, .1, 1), boxes[0]);
    }

    [Fact]
    public void SmallShape_RequiresStrongAgreementOrNearbyText()
    {
        var shape = new Region(.1, .2, .18, .09, .73);
        Assert.Null(Choose([], [], shape, []));
        Assert.Equal(shape, Choose([shape with { Confidence = .95 }], [], shape, []));
        var strong = shape with { Confidence = .91 };
        Assert.Equal(strong, Choose([], [], strong, []));
    }

    [Fact]
    public void RepeatingLowContrastTexture_DoesNotHideLogo()
    {
        var text = new Region(.2, .3, .23, .06, .98);
        var pixels = new byte[FineWidth * FineHeight * 4];
        Assert.Null(Choose([text], [text], null, pixels));
    }

    [Fact]
    public void ChangingEitherFile_InvalidatesAnalysis()
    {
        var root = Directory.CreateTempSubdirectory();
        var scene = new EntityAsset { LocalImagePath = Path.Combine(root.FullName, "scene") };
        var logo = new EntityAsset { LocalImagePath = Path.Combine(root.FullName, "logo") };
        HeroTitleIndex.Pair? Resolve() => HeroTitleIndex.CreatePair(root.FullName, scene, logo);
        try
        {
            Assert.Null(Resolve());
            File.WriteAllText(scene.LocalImagePath, "a");
            File.WriteAllText(logo.LocalImagePath, "b");
            var first = Resolve();
            Assert.NotNull(first);
            Assert.Equal(first, Resolve());
            File.AppendAllText(logo.LocalImagePath, "changed");
            var second = Resolve();
            Assert.NotEqual(first, second);
            File.AppendAllText(scene.LocalImagePath, "changed");
            Assert.NotEqual(second, Resolve());
        }
        finally
        {
            root.Delete(true);
        }
    }
}
