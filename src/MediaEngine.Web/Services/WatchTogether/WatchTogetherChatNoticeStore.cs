namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// Where "this profile has read the chat card" is kept (watch-together spec v3 D15, v4 WT-WP12): once for each profile, so it follows the person
/// to every device. It holds one yes or no and never any chat.
/// </summary>
public interface IWatchTogetherChatNoticeStore
{
    /// <summary>True once the profile has agreed to the first-use card.</summary>
    ValueTask<bool> HasSeenFirstUseAsync(Guid profileId);

    /// <summary>Remembers that the profile has agreed.</summary>
    ValueTask MarkFirstUseSeenAsync(Guid profileId);
}

/// <summary>
/// The first-use choice kept for this browser session only. The profile's settings on the Engine have no place for it yet (the existing per-profile
/// maps accept only their own named keys, validated by the Engine), so until the Engine adds one this store forgets when the page is closed and the
/// card is shown again: the safe way round, since the person is told more often, never less.
/// </summary>
public sealed class SessionWatchTogetherChatNoticeStore : IWatchTogetherChatNoticeStore
{
    private readonly HashSet<Guid> _seen = [];

    public ValueTask<bool> HasSeenFirstUseAsync(Guid profileId) => ValueTask.FromResult(_seen.Contains(profileId));

    public ValueTask MarkFirstUseSeenAsync(Guid profileId)
    {
        _seen.Add(profileId);
        return ValueTask.CompletedTask;
    }
}
