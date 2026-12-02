namespace MediaEngine.Api.Services.LiveTv;

/// <summary>
/// The web connection Live TV uses to reach a tuner on the home network, or a provider's playlist and guide. One shared connection. A provider
/// address often holds a password, so nothing built on this ever logs a request address or puts it in an error.
/// </summary>
internal interface ILiveTvHttp
{
    Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct);
}

internal sealed class LiveTvHttp : ILiveTvHttp, IDisposable
{
    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
    })
    {
        // Each caller sets its own time limit from config/live_tv.json; a big guide takes as long as it takes within that.
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

    public void Dispose() => _client.Dispose();
}

/// <summary>A problem with a Live TV source that can be told to the person as it is. The message never holds an address, a login or a response body.</summary>
public sealed class LiveTvSourceException(string message) : Exception(message);
