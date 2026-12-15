using System.Net;
using System.Net.Http.Json;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.Integration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Live TV calls answer an outcome and never throw: a refusal keeps the Engine's own sentence, "tuners busy" keeps what is using them, and an
/// Engine that cannot be reached is its own answer.
/// </summary>
public sealed class EngineApiClientLiveTvTests
{
    private sealed record Seen(HttpMethod Method, string PathAndQuery, string Body);

    private static (EngineApiClient Client, List<Seen> Requests) Client(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var requests = new List<Seen>();
        var http = new HttpClient(new FuncHandler(request =>
        {
            requests.Add(new Seen(request.Method, request.RequestUri!.PathAndQuery, request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty));
            return answer(request);
        }))
        { BaseAddress = new Uri("http://engine.test") };
        return (new EngineApiClient(http, NullLogger<EngineApiClient>.Instance, loggerFactory: NullLoggerFactory.Instance), requests);
    }

    [Fact]
    public async Task Status_ReadsTheSourceCount_FromTheLiveTvStatusAddress()
    {
        var (client, requests) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new LiveTvStatusDto { HasSources = true, SourceCount = 2 }),
        });

        var outcome = await client.GetLiveTvStatusAsync();

        Assert.True(outcome.IsOk);
        Assert.Equal(2, outcome.Value!.SourceCount);
        Assert.Equal("/livetv/status", Assert.Single(requests).PathAndQuery);
    }

    [Fact]
    public async Task SettingsUseTheEnginesLiveTvRoutes()
    {
        var (client, requests) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) });
        var profile = Guid.NewGuid();

        await client.GetLiveTvSourcesAsync();
        await client.GetLiveTvTunersAsync();
        await client.GetLiveTvRecordingSettingsAsync();
        await client.GetLiveTvRecordingPermissionsAsync();
        await client.SetLiveTvRecordingSettingsAsync(new SetLiveTvRecordingSettingsRequest());
        await client.SetLiveTvRecordingPermissionAsync(profile, new SetLiveTvRecordingPermissionRequest());

        Assert.Equal([
            "GET /livetv/sources", "GET /livetv/tuners", "GET /livetv/recording-settings", "GET /livetv/recording-permissions",
            "PUT /livetv/recording-settings", $"PUT /livetv/recording-permissions/{profile:D}",
        ], requests.Select(r => $"{r.Method} {r.PathAndQuery}"));
    }

    [Fact]
    public async Task ARefusal_KeepsTheEnginesSentenceAndCode_AndIsNotAFailure()
    {
        var (client, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = JsonContent.Create(new { title = "Not allowed", detail = "Recording is not turned on for this profile.", code = "recording_not_allowed", status = 403 }),
        });

        var outcome = await client.ScheduleLiveTvRecordingAsync(new ScheduleLiveTvRecordingRequest());

        Assert.False(outcome.IsOk);
        Assert.Equal(403, outcome.Status);
        Assert.Equal("recording_not_allowed", outcome.Code);
        Assert.Equal("Recording is not turned on for this profile.", outcome.Message);
        Assert.False(outcome.Unreachable);
    }

    [Fact]
    public async Task TunersBusy_CarriesWhatIsUsingTheStreams_SoThePersonCanStopOne()
    {
        var busy = new LiveTvBusyResponse
        {
            Message = "Both tuners are in use.",
            SourceName = "Living room box",
            Limit = 2,
            InUse = [new LiveTvTunerUseDto { Kind = "recording", Title = "The News" }, new LiveTvTunerUseDto { Kind = "live", Title = "Weather" }],
        };
        var (client, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(busy) });

        var outcome = await client.StartLiveTvStreamAsync(Guid.NewGuid());

        Assert.False(outcome.IsOk);
        Assert.Equal("Both tuners are in use.", outcome.Busy!.Message);
        Assert.Equal(2, outcome.Busy.InUse.Count);
    }

    [Fact]
    public async Task StartingAStream_SaysItIsTheWebDashboard()
    {
        var (client, requests) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new LiveTvStreamDto()) });

        await client.StartLiveTvStreamAsync(Guid.NewGuid());

        var request = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/livetv/streams", request.PathAndQuery);
        Assert.Contains("\"client\":\"web\"", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEngineThatCannotBeReached_IsItsOwnAnswer_AndNothingThrows()
    {
        var http = new HttpClient(new FuncHandler(_ => throw new HttpRequestException("down"))) { BaseAddress = new Uri("http://engine.test") };
        var client = new EngineApiClient(http, NullLogger<EngineApiClient>.Instance, loggerFactory: NullLoggerFactory.Instance);

        var outcome = await client.GetLiveTvSourcesAsync();

        Assert.False(outcome.IsOk);
        Assert.True(outcome.Unreachable);
        Assert.False(string.IsNullOrWhiteSpace(outcome.Message));
    }

    [Fact]
    public async Task ThePagedReads_SendTheSearchAndPageInTheAddress()
    {
        var (client, requests) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new LiveTvChannelsResponse()) });
        var source = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

        await client.GetLiveTvSourceChannelsAsync(source, "news & more", 50, 100);

        var path = Assert.Single(requests).PathAndQuery;
        Assert.StartsWith($"/livetv/sources/{source:D}/channels?", path, StringComparison.Ordinal);
        Assert.Contains("search=news%20%26%20more", path, StringComparison.Ordinal);
        Assert.Contains("limit=50", path, StringComparison.Ordinal);
        Assert.Contains("offset=100", path, StringComparison.Ordinal);
    }

    private sealed class FuncHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}
