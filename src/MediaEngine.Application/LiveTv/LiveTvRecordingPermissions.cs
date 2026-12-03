using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Who may record (spec live-tv-and-dvr D8). Guide and live viewing follow library access; recording needs a permission the administrator gives
/// per profile. An administrator always may. A profile the administrator never chose for is allowed, except a Kids profile, which is off until
/// the administrator turns it on.
/// </summary>
public sealed class LiveTvRecordingPermissions(LiveTvRecordingRepository recordings)
{
    public async Task<bool> CanRecordAsync(LiveTvCaller caller, CancellationToken ct)
    {
        if (caller.IsAdministrator)
        {
            return true;
        }

        var chosen = await recordings.FindPermissionAsync(caller.ProfileId, ct).ConfigureAwait(false);
        return chosen ?? DefaultFor(caller.IsKids);
    }

    /// <summary>Refuses with a plain sentence when the caller may not record.</summary>
    public async Task RequireAsync(LiveTvCaller caller, CancellationToken ct)
    {
        if (!await CanRecordAsync(caller, ct).ConfigureAwait(false))
        {
            throw new LiveTvRefusedException(
                LiveTvRefusal.Forbidden,
                caller.IsKids
                    ? "Recording is turned off for this profile. Ask an administrator to turn it on."
                    : "This profile may not record. Ask an administrator to allow it.");
        }
    }

    /// <summary>The default for a profile the administrator never chose for.</summary>
    public static bool DefaultFor(bool isKids) => !isKids;
}
