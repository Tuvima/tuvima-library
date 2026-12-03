namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Who is asking, as far as Live TV cares (spec live-tv-and-dvr D8, D10): the profile, whether it is an administrator or a Kids profile, and the
/// profile's content limit as a yes or no for a broadcast rating. The shell builds it from the request; nothing here knows about web requests.
/// </summary>
/// <param name="ProfileId">The profile acting.</param>
/// <param name="DisplayName">The profile's name, shown to other people ("Alex is watching ...").</param>
/// <param name="IsAdministrator">An administrator may stop anyone's stream or recording and set the recording choices.</param>
/// <param name="IsKids">A Kids profile may not record unless the administrator allowed it.</param>
/// <param name="AllowsRating">Whether this profile's content limit allows a program with the given broadcast rating; null allows everything.</param>
public sealed record LiveTvCaller(Guid ProfileId, string DisplayName, bool IsAdministrator, bool IsKids, Func<string?, bool>? AllowsRating = null)
{
    public bool AllowsContentRating(string? rating) => AllowsRating?.Invoke(rating) ?? true;
}

/// <summary>Why a request was refused. The endpoint maps each to a status code; the message is a plain sentence for the person.</summary>
public enum LiveTvRefusal
{
    NotFound,
    Forbidden,
    BadRequest,

    /// <summary>The tuners or streams are all in use (see <see cref="LiveTvBusyException"/>).</summary>
    Busy,

    /// <summary>Something outside the Engine's control stopped it (the tuner did not answer, FFmpeg is missing, the folder is not set up).</summary>
    Unavailable,
}

/// <summary>A request the Engine refuses with a plain sentence. Never carries an address or a login.</summary>
public class LiveTvRefusedException(LiveTvRefusal kind, string message, string? code = null) : Exception(message)
{
    public LiveTvRefusal Kind { get; } = kind;

    /// <summary>A fixed word a client can switch on (for example <c>disk_low</c>), or null.</summary>
    public string? Code { get; } = code;
}

/// <summary>Every stream of a source is in use. Names what is using them so the person can choose to stop one (spec D7).</summary>
public sealed class LiveTvBusyException(LiveTvBusy busy) : LiveTvRefusedException(LiveTvRefusal.Busy, busy.Message, "tuners_busy")
{
    public LiveTvBusy Busy { get; } = busy;
}
