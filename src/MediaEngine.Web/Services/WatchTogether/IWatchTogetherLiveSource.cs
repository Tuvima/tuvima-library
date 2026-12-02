using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// The live channel as <see cref="WatchTogetherState"/> sees it: pushes about a room and about invitations, and the two hub methods that start and
/// stop them. The Dashboard's one Engine connection implements it; a test uses a hand-written one.
/// </summary>
public interface IWatchTogetherLiveSource
{
    /// <summary>The room changed (someone joined, left, paused, sought; a wait began or ended).</summary>
    event Action<WatchTogetherSessionDto>? SessionChanged;

    /// <summary>The room is over, or this person was taken out of it.</summary>
    event Action<WatchTogetherEndedDto>? SessionEnded;

    /// <summary>This person was invited.</summary>
    event Action<WatchTogetherInviteDto>? Invited;

    /// <summary>The live connection came up (first time or after a drop); a room's push must be asked for again.</summary>
    event Action? Connected;

    /// <summary>Ask for a room's pushes. False when the live connection is not up; the reports still keep the picture current.</summary>
    Task<bool> SubscribeAsync(Guid sessionId, CancellationToken ct = default);

    Task UnsubscribeAsync(Guid sessionId, CancellationToken ct = default);
}
