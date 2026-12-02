using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

public sealed class VersionChooserTests
{
    private static readonly string[] English = ["en"];

    private static ReadyVersion Original(int height = 2160, string codec = "hevc", bool hdr = false, params string[] languages)
        => new(VersionKind.Original, height, codec, hdr, languages.Length == 0 ? ["en", "fr"] : languages);

    private static readonly ReadyVersion High = new(VersionKind.High, 1080, "h264", false, English);
    private static readonly ReadyVersion Mobile = new(VersionKind.Mobile, 480, "h264", false, English);

    private static DeviceAbilities Device(int maxHeight, bool hdr = false, params string[] codecs)
        => new(maxHeight, new HashSet<string>(codecs.Length == 0 ? ["h264"] : codecs, StringComparer.OrdinalIgnoreCase), hdr);

    private static ReadyVersion? Choose(
        IReadOnlyList<ReadyVersion> versions,
        DeviceAbilities device,
        ConnectionQuality connection = ConnectionQuality.Good,
        bool dataSaver = false,
        bool originalChosen = false,
        string? language = null)
        => VersionChooser.Choose(originalChosen, versions, device, connection, dataSaver, language);

    [Fact]
    public void AnOriginalQualityChoice_AlwaysWins_EvenOnCellularWithDataSaver()
    {
        var original = Original();

        var chosen = Choose([original, High, Mobile], Device(480), ConnectionQuality.Cellular, dataSaver: true, originalChosen: true);

        Assert.Same(original, chosen);
    }

    [Fact]
    public void AnOriginalQualityChoice_WithNoOriginalReady_FallsBackToTheLiveLadder()
    {
        Assert.Null(Choose([High, Mobile], Device(1080), originalChosen: true));
    }

    [Fact]
    public void ADeviceThatPlaysTheOriginalDirectly_OnAGoodConnection_GetsTheOriginal_SoMobileIsNotForcedOnPhones()
    {
        var original = Original(2160, "hevc");

        var chosen = Choose([original, High, Mobile], Device(2160, hdr: false, "h264", "hevc"));

        Assert.Same(original, chosen);
    }

    [Fact]
    public void AnOriginalTheDeviceCannotDecode_GetsHigh_WhenTheDeviceShows1080p()
    {
        var chosen = Choose([Original(2160, "av1"), High, Mobile], Device(1080));

        Assert.Same(High, chosen);
    }

    [Fact]
    public void AnHdrOriginal_OnADeviceWithoutHdr_GetsAnSdrVersion()
    {
        var chosen = Choose([Original(1080, "h264", hdr: true), Mobile], Device(1080, hdr: false));

        Assert.Same(Mobile, chosen);
    }

    [Fact]
    public void AnHdrOriginal_OnADeviceWithHdr_PlaysTheOriginal()
    {
        var original = Original(1080, "h264", hdr: true);

        Assert.Same(original, Choose([original, Mobile], Device(1080, hdr: true)));
    }

    [Fact]
    public void AVersionTallerThanTheDevicesMaximum_IsNeverChosen()
    {
        var chosen = Choose([Original(2160, "h264"), High, Mobile], Device(720));

        Assert.Same(Mobile, chosen);
    }

    [Theory]
    [InlineData(ConnectionQuality.Weak)]
    [InlineData(ConnectionQuality.Cellular)]
    public void AWeakOrCellularConnection_GetsMobile_EvenWhenTheOriginalCouldPlay(ConnectionQuality connection)
    {
        var chosen = Choose([Original(1080, "h264"), High, Mobile], Device(1080), connection);

        Assert.Same(Mobile, chosen);
    }

    [Fact]
    public void AWeakConnection_WithOnlyHighReady_GetsHigh()
    {
        var chosen = Choose([Original(2160, "hevc"), High], Device(1080), ConnectionQuality.Weak);

        Assert.Same(High, chosen);
    }

    [Fact]
    public void DataSaver_OnAGoodConnection_GoesOneStepLowerThanTheBest()
    {
        var original = Original(1080, "h264");

        Assert.Same(High, Choose([original, High, Mobile], Device(1080), dataSaver: true));
        Assert.Same(Mobile, Choose([High, Mobile], Device(1080), dataSaver: true));
    }

    [Fact]
    public void DataSaver_WithOnlyOneChoice_StaysOnIt()
    {
        var original = Original(1080, "h264");

        Assert.Same(original, Choose([original], Device(1080), dataSaver: true));
    }

    [Fact]
    public void OnlyVersionsHoldingThePersonsAudioLanguageQualify()
    {
        var frenchMobile = new ReadyVersion(VersionKind.Mobile, 480, "h264", false, ["fr"]);

        var chosen = Choose([Original(1080, "h264", false, "en"), frenchMobile], Device(1080), ConnectionQuality.Cellular, language: "fr");

        Assert.Same(frenchMobile, chosen);
    }

    [Fact]
    public void ARegionalLanguageTagMatchesItsLanguage()
    {
        Assert.Same(Mobile, Choose([Mobile], Device(1080), language: "en-US"));
    }

    [Fact]
    public void WhenNoVersionHoldsTheLanguage_TheLiveLadderIsUsed()
    {
        Assert.Null(Choose([Original(1080, "h264", false, "en"), High, Mobile], Device(1080), language: "de"));
    }

    [Fact]
    public void WhenNothingIsReady_TheLiveLadderIsUsed()
    {
        Assert.Null(Choose([], Device(1080)));
    }

    [Fact]
    public void WhenNoReadyVersionSuitsTheDevice_TheLiveLadderIsUsed()
    {
        Assert.Null(Choose([Original(2160, "hevc"), High], Device(720)));
    }

    [Fact]
    public void ADeviceThatReportsNoCodecs_IsNotAssumedToPlayAnything()
    {
        var unknown = new DeviceAbilities(2160, new HashSet<string>(), SupportsHdr: false);

        Assert.Null(Choose([Original(1080, "h264"), High, Mobile], unknown));
    }
}
