using System.Net;
using System.Text;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.LiveTv;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.LiveTv;
using MediaEngine.Storage.Secrets;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Tests.LiveTv;

/// <summary>A stand-in for the web: answers by address, records every address asked, and fails like an unreachable host for any other.</summary>
internal sealed class FakeLiveTvHttp : ILiveTvHttp
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);

    public List<string> Asked { get; } = [];

    public void Answer(string address, string body, HttpStatusCode status = HttpStatusCode.OK) =>
        _answers[address] = () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };

    public void AnswerBytes(string address, byte[] body) =>
        _answers[address] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    public void Remove(string address) => _answers.Remove(address);

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var address = request.RequestUri!.ToString();
        Asked.Add(address);
        if (_answers.TryGetValue(address, out var answer))
        {
            return Task.FromResult(answer());
        }

        // The message names the host, as a real failure does: the code under test must not repeat it.
        throw new HttpRequestException($"No such host is known ({request.RequestUri.Host}).");
    }
}

/// <summary>Answers the discovery broadcast the way boxes on the network would.</summary>
internal sealed class FakeDiscoveryTransport(params (IPAddress From, byte[] Data)[] answers) : ITunerDiscoveryTransport
{
    public int Broadcasts { get; private set; }

    public Task<IReadOnlyList<(IPAddress From, byte[] Data)>> BroadcastAsync(byte[] request, TimeSpan listenFor, CancellationToken ct)
    {
        Broadcasts++;
        return Task.FromResult<IReadOnlyList<(IPAddress, byte[])>>(answers);
    }
}

/// <summary>An on-air guide reader that returns what the test gives it.</summary>
internal sealed class FakeOnAirGuideReader(Func<IReadOnlyList<LiveTvChannel>, IReadOnlyList<OnAirProgram>> programs) : IOnAirGuideReader
{
    public bool CanRead(LiveTvSource source) => source.Kind == LiveTvSourceKinds.NetworkTuner;

    public Task<IReadOnlyList<OnAirProgram>> ReadAsync(LiveTvSource source, IReadOnlyList<LiveTvChannel> channels, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        Task.FromResult(programs(channels));
}

internal sealed class FakeUsbLister(bool canScan, params UsbDevice[] devices) : IUsbDeviceLister
{
    public bool CanScan => canScan;

    public IReadOnlyList<UsbDevice> List() => devices;
}

/// <summary>Keeps every message a component logs, so a test can check that no address or login was written.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception));
        if (exception is not null)
        {
            Messages.Add(exception.ToString());
        }
    }
}

/// <summary>A real temporary data store, a real encrypted keys store, and the Live TV services wired together with fakes for the network.</summary>
internal sealed class LiveTvTestKit : IDisposable
{
    public const string PlaylistAddress = "https://provider.example/get.php?username=shy&password=hunter2secret";
    public const string GuideAddress = "https://provider.example/xmltv.php?username=shy&password=hunter2secret";

    public static readonly DateTimeOffset Start = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    public LiveTvTestKit(int bigPlaylistThreshold = 500)
    {
        Root = Path.Combine(Path.GetTempPath(), $"tuvima-live-tv-{Guid.NewGuid():N}");
        ConfigDirectory = Path.Combine(Root, "config");
        Directory.CreateDirectory(ConfigDirectory);
        File.WriteAllText(
            Path.Combine(ConfigDirectory, "live_tv.json"),
            $"{{\"big_playlist_channel_threshold\":{bigPlaylistThreshold},\"scheduler_tick_seconds\":5}}");
        DapperConfiguration.Configure();
        Database = new DatabaseConnection(Path.Combine(Root, "library.db"));
        Database.InitializeSchema();
        Database.RunStartupChecks();
        Secrets = new ConfigFolderSecretsStore(ConfigDirectory, new FileSecretsRootKey(Path.Combine(Root, "data", "root.key")));
        Configuration = new ConfigurationDirectoryLoader(ConfigDirectory, Secrets);
        Clock = new MutableClock(Start);
        Signals = new WorkSignal(Clock);
        Operations = new MediaOperationRepository(Database, Signals);
        Sources = new LiveTvSourceRepository(Database);
        Channels = new LiveTvChannelRepository(Database);
        Guide = new LiveTvGuideRepository(Database);
        Queue = new LiveTvRefreshQueue(Operations);
        SourceSecrets = new LiveTvSourceSecrets(Secrets);
        Reader = new LiveTvContentReader(Http, Configuration);
        Tuners = new HdHomeRunClient(Http, Configuration);
        SourceService = new LiveTvSourceService(Sources, Channels, SourceSecrets, Tuners, Queue, Configuration, Clock);
    }

    public string Root { get; }

    public string ConfigDirectory { get; }

    public DatabaseConnection Database { get; }

    public IConfigSecretsStore Secrets { get; }

    public IConfigurationLoader Configuration { get; }

    public MutableClock Clock { get; }

    public WorkSignal Signals { get; }

    public MediaOperationRepository Operations { get; }

    public FakeLiveTvHttp Http { get; } = new();

    public ReversingSecretStore Protector { get; } = new();

    public LiveTvSourceRepository Sources { get; }

    public LiveTvChannelRepository Channels { get; }

    public LiveTvGuideRepository Guide { get; }

    public LiveTvRefreshQueue Queue { get; }

    public LiveTvSourceSecrets SourceSecrets { get; }

    public LiveTvContentReader Reader { get; }

    public HdHomeRunClient Tuners { get; }

    public LiveTvSourceService SourceService { get; }

    public CapturingLogger<LiveTvRefreshService> RefreshLog { get; } = new();

    public LiveTvRefreshService RefreshService(params IOnAirGuideReader[] onAir) =>
        new(Sources, Channels, Guide, SourceSecrets, Protector, Reader, Tuners, onAir, Configuration, Clock, RefreshLog);

    public const string TunerAddress = "192.168.1.40";

    /// <summary>What an HDHomeRun answers on its own web page.</summary>
    public void AddTunerOnTheNetwork(string address = TunerAddress, string deviceId = "10ABCDEF", int tuners = 4)
    {
        Http.Answer($"http://{address}/discover.json",
            $"{{\"FriendlyName\":\"HDHomeRun Connect\",\"ModelNumber\":\"HDHR5-4US\",\"DeviceID\":\"{deviceId}\",\"TunerCount\":{tuners}}}");
        Http.Answer($"http://{address}/lineup.json",
            $"[{{\"GuideNumber\":\"7.1\",\"GuideName\":\"KABC\",\"URL\":\"http://{address}:5004/auto/v7.1\"}},"
            + $"{{\"GuideNumber\":\"5.1\",\"GuideName\":\"KNBC\",\"URL\":\"http://{address}:5004/auto/v5.1\"}},"
            + $"{{\"GuideNumber\":\"9.1\",\"GuideName\":\"Locked\",\"DRM\":1,\"URL\":\"http://{address}:5004/auto/v9.1\"}}]");
    }

    public void Dispose()
    {
        Database.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // A leftover temporary folder is harmless.
        }
    }
}

internal static class LiveTvSamples
{
    /// <summary>A small playlist written for the tests: two groups, one repeated id, one channel with no id, a bare URL and a line to skip.</summary>
    public const string Playlist = """
        #EXTM3U url-tvg="https://guide.example/epg.xml"
        #EXTINF:-1 tvg-id="news.one" tvg-chno="101" tvg-name="News One" group-title="News",News One HD
        https://stream.example/live/101.ts
        #EXTINF:-1 tvg-id="sport.one" group-title="Sports",Sport One
        https://stream.example/live/102.ts
        #EXTINF:-1 group-title="Sports",Sport Two
        https://stream.example/live/103.ts
        #EXTINF:-1 tvg-id="news.one" group-title="News",News One Backup
        https://stream.example/live/104.ts
        #EXTINF:-1,Odd Channel
        #EXTGRP:Misc
        https://stream.example/live/105.ts
        https://stream.example/live/bare.ts
        """;

    /// <summary>A guide that knows news.one by id, "Sport Two" by name only, and nothing else.</summary>
    public static string Xmltv(DateTimeOffset now) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <tv generator-info-name="test">
          <channel id="news.one"><display-name>News One</display-name></channel>
          <channel id="guide-sport-2"><display-name>Sport Two</display-name><display-name>SPORT 2</display-name></channel>
          <channel id="unused"><display-name>Unused</display-name></channel>
          <programme start="{Stamp(now.AddHours(-1))}" stop="{Stamp(now.AddHours(1))}" channel="news.one">
            <title lang="en">Evening News</title><sub-title>Top stories</sub-title><desc>What happened today.</desc>
            <category>News</category><rating system="TV"><value>TV-G</value></rating>
            <episode-num system="xmltv_ns">2.4.</episode-num>
          </programme>
          <programme start="{Stamp(now.AddHours(1))}" stop="{Stamp(now.AddHours(2))}" channel="news.one"><title>Weather</title></programme>
          <programme start="{Stamp(now.AddHours(-1))}" stop="{Stamp(now.AddHours(1))}" channel="guide-sport-2"><title>Match</title></programme>
          <programme start="{Stamp(now.AddHours(-1))}" stop="{Stamp(now.AddHours(1))}" channel="unused"><title>Nobody watches</title></programme>
          <programme start="{Stamp(now.AddDays(60))}" stop="{Stamp(now.AddDays(60).AddHours(1))}" channel="news.one"><title>Too far ahead</title></programme>
        </tv>
        """;

    public static string Stamp(DateTimeOffset time) => time.ToUniversalTime().ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + " +0000";
}
