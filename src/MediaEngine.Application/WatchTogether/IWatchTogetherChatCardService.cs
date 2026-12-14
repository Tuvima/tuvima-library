using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.WatchTogether;

/// <summary>
/// The first-use chat card and each profile's answer (watch-together spec v5 D34 and D35). The wording lives here and nowhere else: the Dashboard and
/// every app read it from the Engine, so the lawyer's review before beta changes one place. The answer is one yes or no per profile, kept in the
/// profile's Watch Together settings; it never holds chat. A person reads and changes only their own answer.
/// </summary>
public interface IWatchTogetherChatCardService
{
    /// <summary>The card's wording and whether the caller's profile has agreed.</summary>
    Task<WatchTogetherCall<WatchTogetherChatCardDto>> GetAsync(RequestAuthority caller, CancellationToken ct);

    /// <summary>Records the caller's own answer: true for "Chat", false to see the card again.</summary>
    Task<WatchTogetherCall<WatchTogetherChatCardDto>> SetAgreedAsync(RequestAuthority caller, bool agreed, CancellationToken ct);
}
