using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>Where the room connection is, as the panel words it.</summary>
public enum WatchTogetherChatPhase
{
    /// <summary>Nothing started: the person has not opened chat yet.</summary>
    Idle,

    /// <summary>Asking for a seat or waiting for the room to answer (also between retries).</summary>
    Connecting,

    /// <summary>In the room.</summary>
    Joined,

    /// <summary>Not in the room, with a quiet note saying why.</summary>
    Stopped,
}

/// <summary>What the browser's chat client gets for a seat (Dashboard to its own page only, never sent to the Engine). Never carries a person's Tuvima ID.</summary>
public sealed record WatchTogetherChatSeatReply(bool Ok, string? Code, string? Ticket, string? Address, string? Seat, string? Heading)
{
    public static WatchTogetherChatSeatReply Refused(string code) => new(false, code, null, null, null, null);
}

/// <summary>The message a person opened the options of: only ids and a name, never the words.</summary>
public sealed record WatchTogetherChatMenuTarget(string MessageId, string Seat, string Name);

/// <summary>
/// The Dashboard's picture of Watch Together chat for the room this person is in (watch-together spec v4, WT-WP9 and WT-WP12). Scoped to the
/// circuit. It holds what the screen needs: whether chat is available and on, the room's heading, how many are here, one quiet note and which message's
/// menu is open. It never holds a message: the room's list is drawn by the browser (<c>wwwroot/js/watch-together-chat.js</c>), so chat text never
/// reaches this server, is never stored and is never logged. Playback is never touched: every failure here is a quiet note.
/// </summary>
public sealed class WatchTogetherChatState : IDisposable
{
    private readonly IEngineApiClient _api;
    private readonly WatchTogetherState _together;
    private readonly IWatchTogetherChatNoticeStore _notices;
    private readonly HashSet<Guid> _removed = [];
    private readonly HashSet<string> _muted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _blocked = new(StringComparer.Ordinal);
    private Guid? _sessionId;
    private bool _disposed;

    public WatchTogetherChatState(IEngineApiClient api, WatchTogetherState together, IWatchTogetherChatNoticeStore notices)
    {
        _api = api;
        _together = together;
        _notices = notices;
        _together.Changed += HandleTogetherChanged;
        FollowSession();
    }

    /// <summary>What the Engine said about chat for this room; null until it answered (or when it could not be asked).</summary>
    public WatchTogetherChatStatusDto? Status { get; private set; }

    public WatchTogetherChatPhase Phase { get; private set; }

    /// <summary>The panel is open (a closed panel keeps its connection once started, so earlier messages stay while the person watches).</summary>
    public bool PanelOpen { get; private set; }

    /// <summary>The room has been started for this person at least once in this session; the connection then stays until they leave.</summary>
    public bool Started { get; private set; }

    /// <summary>The profile has agreed to the first-use card.</summary>
    public bool FirstUseAccepted { get; private set; }

    /// <summary>The first-use card's wording, read from the Engine (one text for every app); null until it answered.</summary>
    public WatchTogetherChatCardDto? Card { get; private set; }

    /// <summary>The server's own name from the room, then from the Engine, then "Chat".</summary>
    public string Heading => !string.IsNullOrWhiteSpace(_roomHeading) ? _roomHeading! : !string.IsNullOrWhiteSpace(Status?.Heading) ? Status!.Heading! : WatchTogetherChatWording.ChatLabel;

    public int PeopleHere { get; private set; }

    /// <summary>One quiet sentence (a limit reached, "Chat is unavailable", a report sent), or null.</summary>
    public string? Note { get; private set; }

    /// <summary>A message came while the panel was closed.</summary>
    public bool Unread { get; private set; }

    /// <summary>"Try again" makes sense (the chat service was busy or unreachable).</summary>
    public bool CanRetry { get; private set; }

    /// <summary>
    /// The 6-hour chat pass ended while the person was chatting (watch-together spec v5 D37): one quiet line says so. The film is never touched.
    /// </summary>
    public bool PassEnded { get; private set; }

    public WatchTogetherChatMenuTarget? Menu { get; private set; }

    public bool ReportingOpen { get; private set; }

    public WatchTogetherChatCapsDto Caps => Status?.Caps ?? new WatchTogetherChatCapsDto();

    /// <summary>The Chat button can be shown: the server can offer chat (plan, link and address in place).</summary>
    public bool CanChat => Status is { Available: true };

    /// <summary>Chat is on for this session.</summary>
    public bool IsOn => Status is { Available: true, On: true };

    /// <summary>The plan that covered chat has lapsed after the person had agreed to chat: the quiet "Chat is paused" card replaces the chat controls.</summary>
    public bool ShowLapseCard => Status is { Available: false, Reason: WatchTogetherChatReasons.NotInPlan } && FirstUseAccepted;

    public bool IsRemoved(Guid profileId) => _removed.Contains(profileId);

    public bool IsMuted(string seat) => _muted.Contains(seat);

    public bool IsBlocked(string seat) => _blocked.Contains(seat);

    public event Action? Changed;

    private string? _roomHeading;
    private bool _hadPass;

    // -- Following the room ------------------------------------------------------------------------------------------

    private void HandleTogetherChanged() => FollowSession();

    private void FollowSession()
    {
        var id = _together.Session?.SessionId;
        if (id == _sessionId)
        {
            return;
        }

        _sessionId = id;
        Reset();
        if (id is not null)
        {
            _ = RefreshAsync();
        }
        else
        {
            RaiseChanged();
        }
    }

    private void Reset()
    {
        Status = null;
        Phase = WatchTogetherChatPhase.Idle;
        PanelOpen = false;
        Started = false;
        _roomHeading = null;
        PeopleHere = 0;
        Note = null;
        Unread = false;
        CanRetry = false;
        PassEnded = false;
        _hadPass = false;
        Menu = null;
        ReportingOpen = false;
        _removed.Clear();
        _muted.Clear();
        _blocked.Clear();
    }

    /// <summary>Asks the Engine whether chat can be offered in this room, and whether this profile has agreed to the card.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (_sessionId is not { } id)
        {
            return;
        }

        var outcome = await _api.GetWatchTogetherChatStatusAsync(id, ct);
        if (_sessionId != id)
        {
            return;
        }

        // An answer that did not come (the Engine could not be reached, or refused) leaves chat out of the strip: playback is what matters.
        Status = outcome.IsOk ? outcome.Value : null;
        if (_together.ActiveProfileId is { } profile && Status is { Available: true } or { Reason: WatchTogetherChatReasons.NotInPlan })
        {
            // Only a person chat is offered to (or whose plan lapsed) has a card to read; nobody else is asked anything.
            Card = await _notices.GetCardAsync(profile);
            FirstUseAccepted = Card?.Agreed == true;
        }

        RaiseChanged();
    }

    /// <summary>
    /// Lets the panel record what the page's pass-status route said (no secret in it). A pass that was held and is gone means it ended (D37): the
    /// panel then shows "Sign in again to keep chatting". A person who never held a pass is told nothing.
    /// </summary>
    public void SetPassStatus(bool hasPass)
    {
        if (hasPass)
        {
            _hadPass = true;
        }

        var ended = !hasPass && _hadPass;
        if (PassEnded == ended)
        {
            return;
        }

        PassEnded = ended;
        RaiseChanged();
    }

    // -- The panel ---------------------------------------------------------------------------------------------------

    public void OpenPanel()
    {
        PanelOpen = true;
        Unread = false;
        RaiseChanged();
    }

    public void ClosePanel()
    {
        PanelOpen = false;
        Menu = null;
        ReportingOpen = false;
        RaiseChanged();
    }

    public void TogglePanel()
    {
        if (PanelOpen)
        {
            ClosePanel();
        }
        else
        {
            OpenPanel();
        }
    }

    public async Task AcceptFirstUseAsync()
    {
        if (_together.ActiveProfileId is { } profile)
        {
            await _notices.MarkFirstUseSeenAsync(profile);
        }

        FirstUseAccepted = true;
        Card = Card is null ? null : Card with { Agreed = true };
        RaiseChanged();
    }

    /// <summary>Called by the panel once the browser's client is about to start (so the panel keeps it running while closed).</summary>
    public void MarkStarted()
    {
        Started = true;
        Phase = WatchTogetherChatPhase.Connecting;
        Note = null;
        CanRetry = false;
        RaiseChanged();
    }

    public void ClearNote()
    {
        if (Note is null)
        {
            return;
        }

        Note = null;
        RaiseChanged();
    }

    /// <summary>Any member turns chat on or off for the session. Off closes the room on the chat service; playback is untouched.</summary>
    public async Task SetChatAsync(bool on, CancellationToken ct = default)
    {
        if (_sessionId is not { } id)
        {
            return;
        }

        var outcome = await _api.SetWatchTogetherChatAsync(id, on, ct);
        if (_sessionId != id)
        {
            return;
        }

        if (outcome.IsOk && outcome.Value is { } status)
        {
            Status = status;
            Note = null;
            if (!status.On)
            {
                Phase = WatchTogetherChatPhase.Idle;
                Started = false;
                PeopleHere = 0;
            }
        }
        else
        {
            Note = outcome.Unreachable
                ? WatchTogetherChatWording.Unavailable
                : WatchTogetherChatWording.NoteForRefusal(outcome.Code, Caps) ?? WatchTogetherChatWording.Unavailable;
            if (outcome.Code == WatchTogetherChatErrors.NotInPlan)
            {
                await RefreshAsync(ct);
            }
        }

        RaiseChanged();
    }

    // -- What the browser asks for -------------------------------------------------------------------------------------

    /// <summary>A fresh seat ticket and the room address, asked for by the browser's client at every connection and every retry.</summary>
    public async Task<WatchTogetherChatSeatReply> RequestSeatAsync(CancellationToken ct = default)
    {
        if (_sessionId is not { } id || !FirstUseAccepted)
        {
            return WatchTogetherChatSeatReply.Refused(WatchTogetherChatErrors.ChatOff);
        }

        var outcome = await _api.GetWatchTogetherChatSeatAsync(id, ct);
        if (outcome.IsOk && outcome.Value is { } seat)
        {
            return new WatchTogetherChatSeatReply(true, null, seat.Ticket, seat.Address, seat.Seat, seat.Heading);
        }

        var code = outcome.Unreachable ? WatchTogetherChatErrors.Unavailable : outcome.Code ?? WatchTogetherChatErrors.Unavailable;
        if (code is WatchTogetherChatErrors.NotInPlan or WatchTogetherChatErrors.ChatOff)
        {
            // The plan changed or someone turned chat off since the screen last asked: read it again so the controls follow.
            _ = RefreshAsync(ct);
        }

        return WatchTogetherChatSeatReply.Refused(code);
    }

    /// <summary>Something the browser's client reports (never any chat text). See <c>watch-together-chat.js</c> for the kinds.</summary>
    public void ApplyClientEvent(string kind, string? value, int count)
    {
        switch (kind)
        {
            case "connecting":
            case "retrying":
                Phase = WatchTogetherChatPhase.Connecting;
                break;
            case "joined":
                Phase = WatchTogetherChatPhase.Joined;
                _roomHeading = string.IsNullOrWhiteSpace(value) ? _roomHeading : value;
                PeopleHere = count;
                Note = null;
                CanRetry = false;
                break;
            case "presence":
                PeopleHere = count;
                break;
            case "unread":
                Unread = !PanelOpen;
                break;
            case "unavailable":
                Phase = WatchTogetherChatPhase.Stopped;
                Note = WatchTogetherChatWording.NoteForUnavailable(value, Caps);
                CanRetry = value is not ("server_off" or "full" or "not_allowed");
                break;
            case "stopped":
                Phase = WatchTogetherChatPhase.Stopped;
                Note = WatchTogetherChatWording.NoteForRefusal(value, Caps) ?? WatchTogetherChatWording.Unavailable;
                CanRetry = value == WatchTogetherChatErrors.Unavailable;
                break;
            case "removed":
                Phase = WatchTogetherChatPhase.Stopped;
                Note = WatchTogetherChatWording.Removed;
                CanRetry = false;
                break;
            case "closed":
                Phase = WatchTogetherChatPhase.Stopped;
                Note = WatchTogetherChatWording.Closed;
                CanRetry = false;
                break;
            case "chars":
                Note = WatchTogetherChatWording.CharsNote(Caps.Chars);
                break;
            case "error":
                if (WatchTogetherChatWording.NoteForError(value, Caps) is { } errorNote)
                {
                    Note = errorNote;
                }

                break;
            case "done":
                if (value == "report")
                {
                    Note = WatchTogetherChatWording.ReportSent;
                    ReportingOpen = false;
                    Menu = null;
                }

                break;
            default:
                return;
        }

        RaiseChanged();
    }

    /// <summary>A message's "..." was pressed: its menu opens (ids and a name only).</summary>
    public void OpenMenu(string messageId, string seat, string name)
    {
        Menu = new WatchTogetherChatMenuTarget(messageId, seat, name);
        ReportingOpen = false;
        RaiseChanged();
    }

    public void CloseMenu()
    {
        Menu = null;
        ReportingOpen = false;
        RaiseChanged();
    }

    public void BeginReport()
    {
        if (Menu is null)
        {
            return;
        }

        ReportingOpen = true;
        RaiseChanged();
    }

    /// <summary>Records a mute or block the panel just sent through the browser's client, so the menu words the opposite next time.</summary>
    public void RecordHidden(string seat, bool muteOrBlock, bool on)
    {
        var set = muteOrBlock ? _muted : _blocked;
        if (on)
        {
            set.Add(seat);
        }
        else
        {
            set.Remove(seat);
        }

        Menu = null;
        ReportingOpen = false;
        RaiseChanged();
    }

    // -- The owner's removal (administrators only: the Engine refuses anyone else) -----------------------------------------

    /// <summary>Removes (or lets back) the Tuvima ID a profile sits under from this server's chat; every profile under it follows.</summary>
    public async Task SetRemovedAsync(Guid profileId, bool removed, CancellationToken ct = default)
    {
        var outcome = removed
            ? await _api.RemoveWatchTogetherChatPersonAsync(profileId, ct)
            : await _api.UndoRemoveWatchTogetherChatPersonAsync(profileId, ct);
        if (outcome.IsOk)
        {
            if (removed)
            {
                _removed.Add(profileId);
            }
            else
            {
                _removed.Remove(profileId);
            }

            Note = null;
        }
        else
        {
            // 404: that person is not signed in with a Tuvima ID, so they are not in chat. Anything else: the chat service could not be reached.
            Note = outcome.Code == WatchTogetherRefusals.NotFound && !string.IsNullOrWhiteSpace(outcome.Message)
                ? outcome.Message
                : WatchTogetherChatWording.Unavailable;
        }

        RaiseChanged();
    }

    private void RaiseChanged()
    {
        if (!_disposed)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _together.Changed -= HandleTogetherChanged;
    }
}
