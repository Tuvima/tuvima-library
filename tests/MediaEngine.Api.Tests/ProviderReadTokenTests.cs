using MediaEngine.Api.DependencyInjection;

namespace MediaEngine.Api.Tests;

public class ProviderReadTokenTests
{
    [Fact]
    public void KeepsTheLegacyKeyAndMovesTheReadTokenToTheHeader()
    {
        const string endpoint = "https://api.themoviedb.org/3/tv/1?language=en&api_key=";
        using var legacy = new HttpRequestMessage(HttpMethod.Get, endpoint + "legacy");
        ProviderReadTokenHandler.Prepare(legacy);
        Assert.Null(legacy.Headers.Authorization);
        Assert.Contains("api_key=legacy", legacy.RequestUri!.Query);
        using var read = new HttpRequestMessage(HttpMethod.Get, endpoint + "eyJdemo.one.two&season=3");
        ProviderReadTokenHandler.Prepare(read);
        Assert.Equal("?language=en&season=3", read.RequestUri!.Query);
        Assert.Equal("Bearer eyJdemo.one.two", read.Headers.Authorization?.ToString());
    }

    [Theory]
    [InlineData("http://api.themoviedb.org")]
    [InlineData("https://api.themoviedb.org.invalid")]
    [InlineData("https://api.themoviedb.org:8888")]
    public void NeverForwardsReadTokensToOtherOrigins(string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, origin + "/?api_key=eyJfake.test.token");
        Assert.Throws<InvalidOperationException>(() => ProviderReadTokenHandler.Prepare(request));
        Assert.Null(request.Headers.Authorization);
    }
}
