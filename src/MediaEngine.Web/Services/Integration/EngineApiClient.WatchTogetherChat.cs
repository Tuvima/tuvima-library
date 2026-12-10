using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    // -- Watch Together chat (/api/v1/watch-together/.../chat) ---------------------------------------------------
    // The same outcome shape as the rest of Watch Together (see EngineApiClient.WatchTogether.cs). The Engine only says whether chat is on and signs a
    // seat ticket; chat text never passes through it or through this client. A 503 ("Chat is unavailable") is answered as the Engine being down, which
    // the screens word as "Chat is unavailable" with playback untouched.

    public Task<WatchTogetherOutcome<WatchTogetherChatStatusDto>> GetWatchTogetherChatStatusAsync(Guid sessionId, CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherChatStatusDto>($"{WatchTogetherBase}/sessions/{sessionId:D}{WatchTogetherChatRoutes.Chat}", ct);

    public Task<WatchTogetherOutcome<WatchTogetherChatStatusDto>> SetWatchTogetherChatAsync(Guid sessionId, bool on, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherChatSwitchDto, WatchTogetherChatStatusDto>(
            HttpMethod.Post, $"{WatchTogetherBase}/sessions/{sessionId:D}{WatchTogetherChatRoutes.Chat}", new WatchTogetherChatSwitchDto { On = on }, ct);

    public Task<WatchTogetherOutcome<WatchTogetherChatSeatDto>> GetWatchTogetherChatSeatAsync(Guid sessionId, CancellationToken ct = default) =>
        WatchTogetherSendAsync<object, WatchTogetherChatSeatDto>(
            HttpMethod.Post, $"{WatchTogetherBase}/sessions/{sessionId:D}{WatchTogetherChatRoutes.Seat}", null, ct);

    public Task<WatchTogetherOutcome<WatchTogetherChatCardDto>> GetWatchTogetherChatCardAsync(CancellationToken ct = default) =>
        WatchTogetherGetAsync<WatchTogetherChatCardDto>($"{WatchTogetherBase}{WatchTogetherChatRoutes.Card}", ct);

    public Task<WatchTogetherOutcome<WatchTogetherChatCardDto>> SetWatchTogetherChatCardAsync(bool agreed, CancellationToken ct = default) =>
        WatchTogetherSendAsync<WatchTogetherChatCardAnswerDto, WatchTogetherChatCardDto>(
            HttpMethod.Put, $"{WatchTogetherBase}{WatchTogetherChatRoutes.Card}", new WatchTogetherChatCardAnswerDto { Agreed = agreed }, ct);

    public Task<WatchTogetherOutcome<bool>> RemoveWatchTogetherChatPersonAsync(Guid profileId, CancellationToken ct = default) =>
        WatchTogetherChatNoContentAsync($"{WatchTogetherBase}{WatchTogetherChatRoutes.Removals}", profileId, ct);

    public Task<WatchTogetherOutcome<bool>> UndoRemoveWatchTogetherChatPersonAsync(Guid profileId, CancellationToken ct = default) =>
        WatchTogetherChatNoContentAsync($"{WatchTogetherBase}{WatchTogetherChatRoutes.RemovalsUndo}", profileId, ct);

    private async Task<WatchTogetherOutcome<bool>> WatchTogetherChatNoContentAsync(string path, Guid profileId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = System.Net.Http.Json.JsonContent.Create(new WatchTogetherChatRemovalDto { ProfileId = profileId }),
        };
        return await WatchTogetherRunAsync<bool>(request, ct, noContent: true);
    }
}
