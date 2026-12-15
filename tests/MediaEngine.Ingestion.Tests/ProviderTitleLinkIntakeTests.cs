using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Extras;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Intelligence;
using MediaEngine.Processors.Models;
using MediaEngine.Providers;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

public sealed class ProviderTitleLinkIntakeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FreshMovieIntake_RescansAndRefreshesOnlyReportedLinkLists(bool hasLinks)
    {
        using var h = new ImportFolderHarness();
        var path = h.WriteImportFile(Path.Combine("Movies", "Glass Harbor (2026).mkv"));
        var processors = new TestProcessorLibraryItem();
        processors.SetResultForPath(path, new ProcessorResult
        {
            FilePath = path,
            DetectedType = MediaType.Movies,
            Claims = [new() { Key = "title", Value = "Glass Harbor", Confidence = 1 }]
        });
        await ImportFolderPipelineTests.RunEngineAsync(h, processors, async () => await h.Assets.FindByPathRootAsync(path) is not null);
        var asset = Assert.IsType<MediaEngine.Domain.Aggregates.MediaAsset>(await h.Assets.FindByPathRootAsync(path));
        var config = Configuration("tmdb");
        using var http = new MovieFixture();
        var titleFolder = Path.Combine(h.MoviesDir, "Glass Harbor");
        Directory.CreateDirectory(titleFolder);
        var localTrailer = Path.Combine(titleFolder, "Glass Harbor-trailer.mp4");
        File.WriteAllText(localTrailer, "local fixture");
        var localContext = new ExtrasLibraryContext(ImportFolderHarness.MoviesLibraryId, [MediaType.Movies], h.MoviesDir, new HashSet<string> { ".mkv", ".mp4" });
        var local = Assert.Single(ExtrasRule.ScanItemFolder(localContext, titleFolder));
        Assert.Equal(localTrailer, local.FilePath);
        var localExtras = new ItemExtraRepository(h.Db.Connection);
        var localId = Guid.NewGuid();
        await localExtras.SyncItemFolderAsync(titleFolder, [new ItemExtra(localId, localContext.LibraryId, titleFolder, localTrailer,
            local.Kind, ItemExtraOrigins.Rule, local.Title, null, 0, local.SizeBytes, null, null, DateTimeOffset.UtcNow)], []);
        http.Detail = hasLinks

            ? """{"id":41,"homepage":"https://film.example/","videos":{"results":[{"type":"Trailer","site":"YouTube","key":"abc","iso_639_1":"en"}]}}"""
            : """{"id":41,"homepage":"","videos":{"results":[]}}""";
        var adapter = new ConfigDrivenAdapter(config, http, NullLogger<ConfigDrivenAdapter>.Instance, NullProviderHealthMonitor.Instance);
        using var conn = h.Db.Connection.CreateConnection();
        conn.Execute("INSERT OR IGNORE INTO metadata_providers(id,name,version) VALUES(@id,'tmdb','1')", new { id = adapter.ProviderId });
        var repo = new MetadataClaimRepository(h.Db.Connection);
        async Task Refresh()
        {
            var claims = await adapter.FetchAsync(new ProviderLookupRequest
            {
                EntityId = asset.Id,
                EntityType = EntityType.MediaAsset,
                MediaType = MediaType.Movies,
                Title = "Glass Harbor",
                Year = "2026",
                Language = "en",
                Country = "US"
            });
            await ScoringHelper.PersistClaimsAndScoreAsync(asset.Id, claims, adapter.ProviderId, repo, h.Canonicals,
                new PriorityCascadeEngine(h.Config, NullLogger<PriorityCascadeEngine>.Instance), h.Config, [adapter], CancellationToken.None);
        }
        async Task<ProviderTitleLinks> Snapshot(string kind)
        {
            var canonical = Assert.Single(await h.Canonicals.GetByEntityAsync(asset.Id), row => row.Key == $"tmdb_movie_links_{kind}");
            return JsonSerializer.Deserialize<ProviderTitleLinks>(canonical.Value, MediaEngineJson.Web)!;
        }
        await Refresh();
        await Refresh();
        var trailers = await Snapshot("trailer");
        Assert.Equal("41", trailers.RecordId);
        Assert.Equal(hasLinks ? 1 : 0, trailers.Links.Count);
        Assert.Single(await repo.GetByEntityAsync(asset.Id), row => row.ClaimKey == "tmdb_movie_links_trailer");
        http.Detail = """{"id":41,"videos":{"results":[]}}""";
        await Refresh();
        Assert.Empty((await Snapshot("trailer")).Links);
        Assert.Equal(hasLinks ? 1 : 0, (await Snapshot("website")).Links.Count);
        Assert.Equal(localId, (await localExtras.GetByPathAsync(localTrailer))?.Id);
        Assert.Equal("local fixture", File.ReadAllText(localTrailer));

        // Select a different record while the old detail lookup is outstanding.
        await repo.InsertBatchAsync([new() { Id = Guid.NewGuid(), EntityId = asset.Id,
            ClaimKey = "tmdb_id", ClaimValue = "42", ProviderId = MediaEngine.Domain.WellKnownProviders.UserManual,
            IsUserLocked = true, ClaimedAt = DateTimeOffset.UtcNow, Confidence = 1 }]);
        http.Detail = """{"id":42,"videos":{"results":[{"type":"Trailer","site":"Vimeo","key":"123"}]}}""";
        http.SearchId = 42;
        await Refresh();
        http.SearchId = 41;
        http.Detail = """{"id":41,"videos":{"results":[]}}""";
        await Refresh();
        Assert.Equal("42", (await Snapshot("trailer")).RecordId);
        Assert.Equal("https://vimeo.com/123", Assert.Single((await Snapshot("trailer")).Links).Url);
    }

    private static ProviderConfiguration Configuration(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        var config = JsonSerializer.Deserialize<ProviderConfiguration>(File.ReadAllText(
            Path.Combine(directory!.FullName, "config", "providers", name + ".json")))!;
        config.HttpClient!.ApiKey = "fixture";
        return config;
    }

    [Fact]
    public async Task FreshTvIntake_MapsShowSeasonAndEpisodeIndependently()
    {
        using var h = new ImportFolderHarness();
        var path = h.WriteImportFile("Glass Harbor S01E01.mkv");
        var processors = new TestProcessorLibraryItem();
        processors.SetResultForPath(path, new ProcessorResult
        {
            FilePath = path,
            DetectedType = MediaType.TV,
            Claims = [new() { Key = "show_name", Value = "Glass Harbor", Confidence = 1 }]
        });
        await ImportFolderPipelineTests.RunEngineAsync(h, processors, async () => await h.Assets.FindByPathRootAsync(path) is not null);
        var asset = await h.Assets.FindByPathRootAsync(path);
        Assert.NotNull(asset);
        var config = Configuration("tvdb");
        var loader = new ConfigurationDirectoryLoader(Path.Combine(h.Root, "fixture-config"));
        loader.SaveProvider(config);
        using var http = new TvFixture();
        var limiter = new ProviderRateLimiterCoordinator();
        var adapter = new ConfigDrivenAdapter(config, http, NullLogger<ConfigDrivenAdapter>.Instance,
            NullProviderHealthMonitor.Instance, rateLimiter: limiter, apiClient: new ProviderApiClient(loader, http, limiter));
        var claims = await adapter.FetchAsync(new ProviderLookupRequest
        {
            EntityId = asset.Id,
            EntityType = EntityType.MediaAsset,
            MediaType = MediaType.TV,
            ShowName = "Glass Harbor",
            SeasonNumber = "1",
            EpisodeNumber = "1",
            Hints = new Dictionary<string, string> { ["tvdb_id"] = "5", ["tvdb_episode_id"] = "7" }
        });
        foreach (var (scope, id) in new[] { ("show", "5"), ("season", "6"), ("episode", "7") })
        {
            var value = Assert.Single(claims, row => row.Key == $"tvdb_{scope}_links_trailer").Value;
            var snapshot = JsonSerializer.Deserialize<ProviderTitleLinks>(value, MediaEngineJson.Web)!;
            Assert.Equal(id, snapshot.RecordId);
            Assert.Equal($"https://video.example/{scope}", Assert.Single(snapshot.Links).Url);
        }
    }

    private sealed class TvFixture : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/v4/login" => """{"data":{"token":"fixture-token"}}""",
                "/v4/series/5/extended" => """{"data":{"id":5,"name":"Glass Harbor","defaultSeasonType":1,"seasons":[{"number":1,"id":6,"type":{"id":1}}],"trailers":[{"url":"https://video.example/show"}]}}""",
                "/v4/episodes/7/extended" => """{"data":{"id":7,"seriesId":5,"number":1,"seasonNumber":1,"trailers":[{"url":"https://video.example/episode"}]}}""",
                "/v4/seasons/6/extended" => """{"data":{"id":6,"trailers":[{"url":"https://video.example/season"}]}}""",
                _ => """{"data":null}"""
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class MovieFixture : HttpMessageHandler, IHttpClientFactory
    {
        public int SearchId { get; set; } = 41;
        public string Detail { get; set; } = "";
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/3/search/movie" => $$"""{"results":[{"id":{{SearchId}},"title":"Glass Harbor","release_date":"2026-01-01"}]}""",
                "/3/movie/41" or "/3/movie/42" => Detail,
                _ => throw new InvalidOperationException("Unexpected metadata request " + request.RequestUri.AbsolutePath)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
