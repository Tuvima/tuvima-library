using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// Where "this profile has read the chat card" and the card's wording are kept (watch-together spec v5 D34): on the Engine, once for each profile, so
/// the answer follows the person to every device and every app. It holds one yes or no and never any chat.
/// </summary>
public interface IWatchTogetherChatNoticeStore
{
    /// <summary>The card's wording and the profile's answer; null when the Engine could not be asked.</summary>
    ValueTask<WatchTogetherChatCardDto?> GetCardAsync(Guid profileId);

    /// <summary>True once the profile has agreed to the first-use card.</summary>
    ValueTask<bool> HasSeenFirstUseAsync(Guid profileId);

    /// <summary>Remembers that the profile has agreed.</summary>
    ValueTask MarkFirstUseSeenAsync(Guid profileId);

    /// <summary>Forgets the answer, so the card is shown again (Settings, "Show it again").</summary>
    ValueTask ClearFirstUseAsync(Guid profileId);
}

/// <summary>The Engine's own record of the answer. The Engine acts for the signed-in profile, so the profile id only says whose answer this is.</summary>
public sealed class EngineWatchTogetherChatNoticeStore(IEngineApiClient api) : IWatchTogetherChatNoticeStore
{
    public async ValueTask<WatchTogetherChatCardDto?> GetCardAsync(Guid profileId)
    {
        var outcome = await api.GetWatchTogetherChatCardAsync();
        return outcome.IsOk ? outcome.Value : null;
    }

    public async ValueTask<bool> HasSeenFirstUseAsync(Guid profileId) => (await GetCardAsync(profileId))?.Agreed == true;

    public async ValueTask MarkFirstUseSeenAsync(Guid profileId) => await api.SetWatchTogetherChatCardAsync(true);

    public async ValueTask ClearFirstUseAsync(Guid profileId) => await api.SetWatchTogetherChatCardAsync(false);
}
