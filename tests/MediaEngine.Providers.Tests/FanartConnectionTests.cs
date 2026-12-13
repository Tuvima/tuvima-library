using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Secrets;

namespace MediaEngine.Providers.Tests;

public class FanartConnectionTests
{
    [Fact]
    public async Task ProjectAndPersonalKeysStayInHeadersAndOnlyOneLookupRunsPerMovie()
    {
        var root = Directory.CreateTempSubdirectory("artwork-");
        try
        {
            var folder = root.CreateSubdirectory("providers");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "fanart_tv.json"), """
                {"name":"fanart_tv","display_name":"Fanart.tv","enabled":true,
                 "provider_id":"c0000015-0000-4000-8000-000000000023","adapter_type":"coded",
                 "http_client":{"timeout_seconds":12},"endpoints":{"api":"https://webservice.fanart.tv/v3.2"}}
                """);
            var store = new ConfigFolderSecretsStore(root.FullName, new FileSecretsRootKey(Path.Combine(root.FullName, "root")));
            await store.SetAsync(SecretOwner.Provider("fanart_tv"), new Dictionary<string,string>
                { ["api_key"] = "example-project", ["client_key"] = "example-personal" });
            using var loader = new ConfigurationDirectoryLoader(root.FullName, store);
            using var recorder = new Recorder();
            var art = new FanartArtworkProvider(loader, recorder, new ProviderRateLimiterCoordinator(), recorder);
            var keys = new Dictionary<string,string> { [BridgeIdKeys.TmdbId] = "75" };
            Assert.Empty(await art.GetAsync(Guid.Empty, MediaType.Movies, keys, default));
            var items = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
                art.GetAsync(Guid.NewGuid(), MediaType.Movies, keys, default)));
            Assert.All(items, item => Assert.Single(item));
            Assert.Equal(1, recorder.Count);
        }
        finally { root.Delete(true); }
    }

    private sealed class Recorder : HttpMessageHandler, IHttpClientFactory, IProviderAudienceGate
    {
        public int Count { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false);
        public Task<bool> MayAskAboutItemAsync(string name, Guid id, CancellationToken ct) => Task.FromResult(id != Guid.Empty);
        public Task<bool> MayAskAboutLibraryAsync(string name, string? library, CancellationToken ct) => Task.FromResult(false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            Assert.Equal("https://webservice.fanart.tv/v3.2/movies/75", request.RequestUri!.AbsoluteUri);
            Assert.Equal("example-project", request.Headers.GetValues("api-key").Single());
            Assert.Equal("example-personal", request.Headers.GetValues("client-key").Single());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"moviebackground":[{"url":"https://assets.fanart.tv/film.jpg"}]}""",
                    System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
