using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Tests;

/// <summary>
/// A stand-in for the Engine's record of the chat card answer (watch-together spec v5 D34): one answer per profile, shared by every
/// <see cref="WatchTogetherChatState"/> that is given the same instance, as the Engine shares it between devices. The wording is a fixed test card,
/// because the real wording lives on the Engine and is checked there.
/// </summary>
public sealed class SessionWatchTogetherChatNoticeStore : IWatchTogetherChatNoticeStore
{
    public static readonly IReadOnlyList<string> CardPoints = ["First point.", "Second point."];

    private readonly HashSet<Guid> _agreed = [];

    public ValueTask<WatchTogetherChatCardDto?> GetCardAsync(Guid profileId) => ValueTask.FromResult<WatchTogetherChatCardDto?>(new WatchTogetherChatCardDto
    {
        Title = "Before you chat",
        Points = CardPoints,
        Accept = "Chat",
        Decline = "Not now",
        Agreed = _agreed.Contains(profileId),
    });

    public ValueTask<bool> HasSeenFirstUseAsync(Guid profileId) => ValueTask.FromResult(_agreed.Contains(profileId));

    public ValueTask MarkFirstUseSeenAsync(Guid profileId)
    {
        _agreed.Add(profileId);
        return ValueTask.CompletedTask;
    }

    public ValueTask ClearFirstUseAsync(Guid profileId)
    {
        _agreed.Remove(profileId);
        return ValueTask.CompletedTask;
    }
}
