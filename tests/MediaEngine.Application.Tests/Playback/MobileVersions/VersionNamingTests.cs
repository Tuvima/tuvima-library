using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

public sealed class VersionNamingTests
{
    [Fact]
    public void Name_PutsTheFixedLabelBesideTheFilmsName()
    {
        Assert.Equal("Dune (2021) - Mobile.mp4", VersionNaming.Name("Dune (2021)", VersionLabel.Mobile));
        Assert.Equal("Dune (2021) - High.mp4", VersionNaming.Name("Dune (2021)", VersionLabel.High));
    }

    [Fact]
    public void Name_WithoutAFilmName_Throws()
    {
        Assert.Throws<ArgumentException>(() => VersionNaming.Name("  ", VersionLabel.Mobile));
    }

    [Theory]
    [InlineData("Dune (2021) - Mobile.mp4", "Dune (2021)", VersionLabel.Mobile)]
    [InlineData("Dune (2021) - High.mp4", "Dune (2021)", VersionLabel.High)]
    [InlineData("Dune (2021) - mobile.MP4", "Dune (2021)", VersionLabel.Mobile)]
    [InlineData("Z:\\Films\\Dune (2021)\\Dune (2021) - Mobile.mp4", "Dune (2021)", VersionLabel.Mobile)]
    [InlineData("/films/Dune (2021)/Dune (2021) - High.mp4", "Dune (2021)", VersionLabel.High)]
    [InlineData("Se7en - Director - Mobile.mp4", "Se7en - Director", VersionLabel.Mobile)]
    public void TryParseVersion_RecognisesAVersionFileAndItsFilm(string fileName, string baseName, VersionLabel label)
    {
        var parsed = VersionNaming.TryParseVersion(fileName);

        Assert.NotNull(parsed);
        Assert.Equal(baseName, parsed.BaseName);
        Assert.Equal(label, parsed.Label);
    }

    [Theory]
    [InlineData("Dune (2021).mkv")]
    [InlineData("Dune (2021).mp4")]
    [InlineData("Dune (2021) - Mobile.mkv")]
    [InlineData("Dune (2021) - Medium.mp4")]
    [InlineData("Dune (2021) - Mobile Edition.mp4")]
    [InlineData("Dune (2021)-Mobile.mp4")]
    [InlineData(" - Mobile.mp4")]
    [InlineData("Mobile.mp4")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseVersion_LeavesEveryOtherFileAlone(string? fileName)
    {
        Assert.Null(VersionNaming.TryParseVersion(fileName));
    }

    [Fact]
    public void ANameMadeByName_IsRecognisedByTryParseVersion()
    {
        foreach (var label in Enum.GetValues<VersionLabel>())
        {
            var parsed = VersionNaming.TryParseVersion(VersionNaming.Name("Heat (1995)", label));

            Assert.Equal(new ParsedVersionName("Heat (1995)", label), parsed);
        }
    }
}
