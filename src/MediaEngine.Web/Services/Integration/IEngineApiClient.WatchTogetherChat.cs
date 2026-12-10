using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /api/v1/watch-together/sessions/{id}/chat - whether chat is available and on for a session, why not when it is not, the room heading and the caps.</summary>
    Task<WatchTogetherOutcome<WatchTogetherChatStatusDto>> GetWatchTogetherChatStatusAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/chat - any member turns chat on or off for the session.</summary>
    Task<WatchTogetherOutcome<WatchTogetherChatStatusDto>> SetWatchTogetherChatAsync(Guid sessionId, bool on, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/sessions/{id}/chat/seat - a fresh seat ticket (2 minutes, used once) and the room connection address for the caller's own profile.</summary>
    Task<WatchTogetherOutcome<WatchTogetherChatSeatDto>> GetWatchTogetherChatSeatAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>GET /api/v1/watch-together/chat/card - the first-use card's wording (one text, kept on the Engine) and whether the signed-in profile has agreed.</summary>
    Task<WatchTogetherOutcome<WatchTogetherChatCardDto>> GetWatchTogetherChatCardAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/watch-together/chat/card - the profile agrees to the card (true) or asks to see it again (false); kept once per profile, on every device.</summary>
    Task<WatchTogetherOutcome<WatchTogetherChatCardDto>> SetWatchTogetherChatCardAsync(bool agreed, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/chat/removals - an administrator removes the Tuvima ID a profile sits under from this server's chat.</summary>
    Task<WatchTogetherOutcome<bool>> RemoveWatchTogetherChatPersonAsync(Guid profileId, CancellationToken ct = default);

    /// <summary>POST /api/v1/watch-together/chat/removals/undo - an administrator lets a removed Tuvima ID back into this server's chat.</summary>
    Task<WatchTogetherOutcome<bool>> UndoRemoveWatchTogetherChatPersonAsync(Guid profileId, CancellationToken ct = default);
}
