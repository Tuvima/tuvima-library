namespace MediaEngine.Application.WatchTogether;

/// <summary>A person in a session as an announcement may name them: the profile (to apply a Kid's setting) and the display name (the only thing that leaves).</summary>
public sealed record WatchTogetherAnnouncedPerson(Guid ProfileId, string DisplayName);

/// <summary>
/// Something that happened in a Watch Together session, handed to the announcer by the room (watch-together spec v2 WP7). It holds only
/// what an announcement may carry: who, what they did and which file. There is no field for chat or reactions.
/// </summary>
/// <param name="EventType">One of <c>WatchTogetherAnnouncementEvents</c>.</param>
/// <param name="SessionId">The room.</param>
/// <param name="Actor">The person who did it, or null when nobody did (a room that ended because nobody was connected).</param>
/// <param name="Members">Everyone in the room after the change. A Kid's profile among them with announcements switched off silences the whole session.</param>
/// <param name="AssetId">The file the room is on, used only to look up a title when the administrator allowed titles.</param>
/// <param name="Action">For a playback change: <c>play</c>, <c>pause</c>, <c>seek</c>, <c>speed</c> or <c>change_title</c>.</param>
/// <param name="Reason">For the end of a session: <c>everyone-left</c>, <c>host-left</c>, <c>idle</c>.</param>
public sealed record WatchTogetherAnnouncement(
    string EventType,
    Guid SessionId,
    WatchTogetherAnnouncedPerson? Actor,
    IReadOnlyList<WatchTogetherAnnouncedPerson> Members,
    Guid? AssetId,
    string? Action = null,
    string? Reason = null);

/// <summary>Plain action words an announcement carries for a playback change.</summary>
public static class WatchTogetherAnnouncedActions
{
    public const string Play = "play";
    public const string Pause = "pause";
    public const string Seek = "seek";
    public const string Speed = "speed";
    public const string ChangeTitle = "change_title";
}

/// <summary>
/// How a room tells the outside what happened (Notifications and signed webhooks). Fire and forget: it returns at once and never throws, so
/// nothing slow or broken outside can hold a room's lock or stop a session.
/// </summary>
public interface IWatchTogetherAnnouncer
{
    void Announce(WatchTogetherAnnouncement announcement);
}

/// <summary>An announcer that says nothing, for tests and hosts with no outside connections.</summary>
public sealed class NullWatchTogetherAnnouncer : IWatchTogetherAnnouncer
{
    public static readonly NullWatchTogetherAnnouncer Instance = new();

    public void Announce(WatchTogetherAnnouncement announcement)
    {
    }
}
