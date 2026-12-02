using System.IO.Compression;
using System.Net;
using System.Text;
using MediaEngine.Api.Services.LiveTv;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Tests.LiveTv;

/// <summary>Reading a playlist (M3U), a guide (XMLTV), the tuner discovery message, and joining channels to a guide.</summary>
public sealed class LiveTvParsingTests
{
    [Fact]
    public async Task APlaylist_GivesEachChannelItsIdNumberNameGroupAndAddress_AndSkipsWhatIsNotAChannel()
    {
        var entries = await M3uPlaylistParser.ParseAsync(new StringReader(LiveTvSamples.Playlist), 1000, CancellationToken.None);

        Assert.Equal(5, entries.Count);
        var first = entries[0];
        Assert.Equal("news.one", first.ProviderChannelId);
        Assert.Equal("101", first.ChannelNumber);
        Assert.Equal("News One HD", first.Name);
        Assert.Equal("News", first.Group);
        Assert.Equal("https://stream.example/live/101.ts", first.StreamAddress);
        Assert.Equal("Misc", entries[4].Group);
        Assert.Equal("Odd Channel", entries[4].Name);
    }

    [Fact]
    public async Task AChannelWithNoId_IsKeyedByNameAndGroup_AndARepeatedIdGetsANumberSoNoChannelIsLost()
    {
        var entries = await M3uPlaylistParser.ParseAsync(new StringReader(LiveTvSamples.Playlist), 1000, CancellationToken.None);

        Assert.Equal("id:news.one", entries[0].Key);
        Assert.Equal("id:news.one#2", entries[3].Key);
        Assert.Equal("name:sport two|sports", entries[2].Key);
        Assert.Equal(entries.Count, entries.Select(entry => entry.Key).Distinct().Count());
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("<html>not a playlist</html>", "does not look like a playlist")]
    [InlineData("#EXTM3U\n#EXTINF:-1,Nothing after\n", "no channels")]
    public async Task APlaylistThatIsNotOneOrHasNoChannels_IsRefusedInPlainWords(string text, string expected)
    {
        var problem = await Assert.ThrowsAsync<LiveTvSourceException>(() => M3uPlaylistParser.ParseAsync(new StringReader(text), 1000, CancellationToken.None));

        Assert.Contains(expected, problem.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task APlaylistWithMoreChannelsThanTheLimit_IsRefused()
    {
        var text = "#EXTM3U\n" + string.Concat(Enumerable.Range(0, 5).Select(i => $"#EXTINF:-1,C{i}\nhttp://x/{i}\n"));

        await Assert.ThrowsAsync<LiveTvSourceException>(() => M3uPlaylistParser.ParseAsync(new StringReader(text), 3, CancellationToken.None));
    }

    [Fact]
    public async Task AGuide_KeepsOnlyTheWantedChannelsInsideTheWindow_WithTimesRatingAndEpisode()
    {
        var now = LiveTvTestKit.Start;
        var kept = new List<XmltvProgramme>();
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(LiveTvSamples.Xmltv(now)));

        var result = await XmltvReader.ReadAsync(
            stream, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "news.one", "guide-sport-2" }, now.AddHours(-3), now.AddDays(14), kept.Add, CancellationToken.None);

        Assert.Equal(3, result.Channels.Count);
        Assert.Equal(["Evening News", "Weather", "Match"], kept.Select(programme => programme.Title));
        var news = kept[0];
        Assert.Equal(now.AddHours(-1), news.Start);
        Assert.Equal("Top stories", news.SubTitle);
        Assert.Equal("TV-G", news.Rating);
        Assert.Equal(3, news.Season);
        Assert.Equal(5, news.Episode);
    }

    [Theory]
    [InlineData("20261202180000 +0000", "2026-12-02T18:00:00+00:00")]
    [InlineData("20261202180000 +0100", "2026-12-02T17:00:00+00:00")]
    [InlineData("202612021800 -0500", "2026-12-02T23:00:00+00:00")]
    [InlineData("20261202180000", "2026-12-02T18:00:00+00:00")]
    public void GuideTimes_AreReadWithTheirOffset(string text, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected), XmltvReader.ParseTime(text));

    [Fact]
    public async Task AFileThatIsNotAGuide_IsRefusedInPlainWords_AndDoctypesAreNotFollowed()
    {
        await using var notGuide = new MemoryStream(Encoding.UTF8.GetBytes("<html><body/></html>"));
        await Assert.ThrowsAsync<LiveTvSourceException>(() => XmltvReader.ReadAsync(notGuide, _ => new HashSet<string>(), DateTimeOffset.MinValue, DateTimeOffset.MaxValue, _ => { }, CancellationToken.None));

        await using var bomb = new MemoryStream(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE tv [<!ENTITY a \"aaaa\">]><tv>&a;</tv>"));
        await Assert.ThrowsAsync<LiveTvSourceException>(() => XmltvReader.ReadAsync(bomb, _ => new HashSet<string>(), DateTimeOffset.MinValue, DateTimeOffset.MaxValue, _ => { }, CancellationToken.None));
    }

    [Fact]
    public void ChannelsAreJoinedToTheGuideByTheirOwnIdFirst_ThenByName_AndAnAmbiguousNameIsLeftUnmatched()
    {
        var channels = new[]
        {
            Channel("News One HD", providerId: "news.one"),
            Channel("Sport Two"),
            Channel("Twin"),
            Channel("Nobody"),
            Channel("News Two", providerId: "wrong.id"),
        };
        var guide = new[]
        {
            new XmltvChannel("news.one", ["News One"]),
            new XmltvChannel("guide-sport-2", ["SPORT TWO", "Sport 2"]),
            new XmltvChannel("twin.a", ["Twin"]),
            new XmltvChannel("twin.b", ["TWIN"]),
            new XmltvChannel("news.two", ["News Two"]),
        };

        var matches = GuideChannelMatcher.Match(channels, guide).ToDictionary(match => match.ChannelId);

        Assert.Equal((LiveTvGuideMatches.Id, "news.one"), (matches[channels[0].Id].Match, matches[channels[0].Id].GuideChannelId));
        Assert.Equal((LiveTvGuideMatches.Name, "guide-sport-2"), (matches[channels[1].Id].Match, matches[channels[1].Id].GuideChannelId));
        Assert.Equal(LiveTvGuideMatches.Unmatched, matches[channels[2].Id].Match);
        Assert.Equal(LiveTvGuideMatches.Unmatched, matches[channels[3].Id].Match);
        Assert.Equal((LiveTvGuideMatches.Name, "news.two"), (matches[channels[4].Id].Match, matches[channels[4].Id].GuideChannelId));
    }

    [Fact]
    public void ADiscoveryReply_RoundTripsThroughTheMessageFormat_AndACorruptOneIsIgnored()
    {
        var request = HdHomeRunProtocol.BuildDiscoverRequest();
        Assert.Equal(0x00, request[0]);
        Assert.Equal(0x02, request[1]);

        var reply = HdHomeRunProtocol.BuildReply(0x10ABCDEF, 4, "http://192.168.1.40:80");
        Assert.True(HdHomeRunProtocol.TryParseReply(reply, IPAddress.Parse("192.168.1.40"), out var announcement));
        Assert.Equal("10ABCDEF", announcement!.DeviceId);
        Assert.Equal(4, announcement.TunerCount);
        Assert.Equal("http://192.168.1.40:80", announcement.BaseUrl);

        reply[8] ^= 0xFF;
        Assert.False(HdHomeRunProtocol.TryParseReply(reply, IPAddress.Loopback, out _));
        Assert.False(HdHomeRunProtocol.TryParseReply(request, IPAddress.Loopback, out _));
        Assert.False(HdHomeRunProtocol.TryParseReply([1, 2, 3], IPAddress.Loopback, out _));
    }

    [Fact]
    public void TheMessageChecksum_IsTheStandardCrc32()
    {
        // The well-known check value of CRC-32 (IEEE) for "123456789".
        Assert.Equal(0xCBF43926u, HdHomeRunProtocol.Crc32(Encoding.ASCII.GetBytes("123456789")));
    }

    [Theory]
    [InlineData("192.168.1.40", true, "http://192.168.1.40")]
    [InlineData("http://192.168.1.40:8080/", true, "http://192.168.1.40:8080")]
    [InlineData("hdhomerun.local", true, "http://hdhomerun.local")]
    [InlineData("hdhomerun", true, "http://hdhomerun")]
    [InlineData("10.0.0.7", true, "http://10.0.0.7")]
    [InlineData("172.20.1.1", true, "http://172.20.1.1")]
    [InlineData("8.8.8.8", false, null)]
    [InlineData("172.32.0.1", false, null)]
    [InlineData("example.com", false, null)]
    [InlineData("https://192.168.1.40", false, null)]
    [InlineData("ftp://192.168.1.40", false, null)]
    [InlineData("", false, null)]
    public void ATunerAddress_IsAcceptedOnlyOnTheHomeNetwork(string typed, bool accepted, string? normalized)
    {
        var ok = LocalNetworkAddress.TryNormalizeTunerAddress(typed, out var address, out var problem);

        Assert.Equal(accepted, ok);
        if (accepted)
        {
            Assert.Equal(normalized, address!.GetLeftPart(UriPartial.Authority));
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(problem));
        }
    }

    [Fact]
    public async Task AGzipGuide_IsUnpackedOnTheWay_AndAFileLargerThanTheLimitIsRefused()
    {
        using var kit = new LiveTvTestKit();
        var packed = new MemoryStream();
        await using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            await gzip.WriteAsync(Encoding.UTF8.GetBytes(LiveTvSamples.Xmltv(LiveTvTestKit.Start)));
        }

        kit.Http.AnswerBytes("https://provider.example/guide.xml.gz", packed.ToArray());
        await using (var stream = await kit.Reader.OpenAsync("https://provider.example/guide.xml.gz", false, 10_000_000, "guide", CancellationToken.None))
        {
            using var text = new StreamReader(stream);
            Assert.StartsWith("<?xml", await text.ReadToEndAsync());
        }

        await using var tooBig = await kit.Reader.OpenAsync("https://provider.example/guide.xml.gz", false, 100, "guide", CancellationToken.None);
        var problem = await Assert.ThrowsAsync<LiveTvSourceException>(async () => await new StreamReader(tooBig).ReadToEndAsync());
        Assert.Contains("larger than", problem.Message, StringComparison.Ordinal);
    }

    private static LiveTvChannel Channel(string name, string? providerId = null) => new()
    {
        Id = Guid.NewGuid(),
        OriginalName = name,
        ProviderChannelId = providerId,
    };
}
