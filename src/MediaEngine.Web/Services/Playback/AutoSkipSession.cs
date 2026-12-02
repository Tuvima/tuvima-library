namespace MediaEngine.Web.Services.Playback;

/// <summary>
/// Remembers, for one playback, which segments have already had their "Skipping" notice and which the person undid (spec player-conveniences D4).
/// A segment gets one notice only: after it ran, or after Undo, it is left to the Skip button, so the player never skips the same part twice
/// against the person's wish.
/// </summary>
public sealed class AutoSkipSession
{
    private readonly HashSet<Guid> _handled = [];

    /// <summary>The segment whose notice is showing now, or null.</summary>
    public Guid? NoticeFor { get; private set; }

    /// <summary>True when this segment has not had its notice yet, and starts it. False for one that already had its notice or was undone.</summary>
    public bool TryBegin(Guid segmentId)
    {
        if (!_handled.Add(segmentId))
        {
            return false;
        }

        NoticeFor = segmentId;
        return true;
    }

    /// <summary>The person pressed Undo: the notice goes away and this segment is never skipped automatically again in this playback.</summary>
    public void Undo() => NoticeFor = null;

    /// <summary>The notice ran to its end and the skip happened.</summary>
    public void Complete() => NoticeFor = null;

    /// <summary>A new film: nothing has had a notice.</summary>
    public void Reset()
    {
        _handled.Clear();
        NoticeFor = null;
    }
}
