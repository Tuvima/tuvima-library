using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Providers.Tests;

public sealed class EditionAndVideoLookupTests
{
    [Theory]
    [InlineData("region", "ca")]
    [InlineData("asin", "B000000002")]
    [InlineData("language", "German")]
    [InlineData("formatType", "Abridged")]
    [InlineData("runtimeLengthMin", "45")]
    [InlineData("narrators", "A different reader")]
    public void AudnexusRequiresACorroboratedEdition(string field, string conflict)
    {
        var request = new ProviderLookupRequest
        {
            MediaType = MediaType.Audiobooks,
            Asin = "B000000001",
            Country = "GB",
            Narrator = "A Reader",
            FileLanguage = "en",
            Hints = new Dictionary<string, string> { ["abridgement"] = "Unabridged", ["edition_duration_seconds"] = "3600" },
        };
        var book = JsonNode.Parse("""
            {"title":"A book","asin":"B000000001","region":"uk","language":"English",
             "narrators":[{"name":"A Reader"}],"formatType":"Unabridged","runtimeLengthMin":60}
            """)!;
        Assert.True(AudnexusEdition.Matches(request, book));
        if (field == "narrators")
        {
            book[field]![0]!["name"] = conflict;
        }
        else
        {
            book[field] = conflict;
        }

        Assert.False(AudnexusEdition.Matches(request, book));
    }

    [Fact]
    public async Task OverlappingVideosUseTwoBatchesAndMapByIdEvenIfResultsAreReversed()
    {
        var root = Directory.CreateTempSubdirectory("video-lookup-");
        try
        {
            var secrets = new ConfigFolderSecretsStore(root.FullName, new FileSecretsRootKey(Path.Combine(root.FullName, "root")));
            await secrets.SetAsync(SecretOwner.Provider("youtube"), new Dictionary<string, string> { ["api_key"] = "synthetic" });
            using var loader = new ConfigurationDirectoryLoader(root.FullName, secrets);
            using var http = new VideoResponses();
            var service = new YoutubeVideoLookup(loader, secrets, http, NullLogger<YoutubeVideoLookup>.Instance);
            var ids = Enumerable.Range(0, 51).Select(i => i.ToString("D11")).Append("00000000001").ToArray();
            var answers = await Task.WhenAll(ids.Select(id => service.QueueDetailsAsync(id, "synthetic", default)));
            Assert.Equal(ids, answers.Select(a => a!.Value.GetProperty("title").GetString()));
            Assert.Equal([50, 1], http.Calls.Select(c => c.Ids.Length));
            Assert.All(http.Calls, c => Assert.True(c.SafeHeader));
            await secrets.SetAsync(SecretOwner.Provider("youtube"), new Dictionary<string, string> { ["api_key"] = "replacement" });
            Assert.Null(await service.QueueDetailsAsync(ids[0], "synthetic", default));
            Assert.Equal(2, http.Calls.Count);
        }
        finally { root.Delete(true); }
    }

    private sealed class VideoResponses : HttpMessageHandler, IHttpClientFactory
    {
        public List<(string[] Ids, bool SafeHeader)> Calls { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!;
            var ids = url.Query.Split("&id=")[1].Split(',');
            Calls.Add((ids, url.Host == "www.googleapis.com" && !url.Query.Contains("synthetic") &&
                request.Headers.GetValues("x-goog-api-key").Single() == "synthetic"));
            var items = ids.Reverse().Select(id => new { id, snippet = new { title = id } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(new { items })) });
        }
    }
}
