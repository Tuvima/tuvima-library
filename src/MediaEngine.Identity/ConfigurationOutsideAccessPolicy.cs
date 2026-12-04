using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Identity;

/// <summary>
/// Outside access is on only while the network settings name a way in this build knows (Tailscale, a direct connection or a custom
/// address). A missing, blank or unrecognised connection mode counts as off, so a hand-edited file never opens the door. The answer
/// is kept for a few seconds so an outside request does not read the file each time; saving the network settings or switching
/// outside access off clears it at once.
/// </summary>
public sealed class ConfigurationOutsideAccessPolicy(IConfigurationLoader configuration, ITuvimaIdLinkRepository tuvimaIdLink, TimeProvider? time = null) : IOutsideAccessPolicy
{
    /// <summary>How long a read of the network settings is reused.</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private bool _cachedOn;
    private bool _cachedTuvimaIdOnly;
    private long _cachedAt;
    private bool _hasCache;

    public bool IsOutsideAccessOn()
    {
        lock (_gate)
        {
            var now = _time.GetTimestamp();
            if (_hasCache && _time.GetElapsedTime(_cachedAt, now) < CacheLifetime)
            {
                return _cachedOn;
            }
        }

        return Refresh().On;
    }

    /// <inheritdoc />
    public bool RequiresTuvimaIdFromOutside()
    {
        lock (_gate)
        {
            if (_hasCache && _time.GetElapsedTime(_cachedAt, _time.GetTimestamp()) < CacheLifetime)
            {
                return _cachedTuvimaIdOnly;
            }
        }

        return Refresh().TuvimaIdOnly;
    }

    private (bool On, bool TuvimaIdOnly) Refresh()
    {
        // Read outside the lock: the file read is the slow part, and two racing readers get the same answer.
        var remote = configuration.LoadNetwork().Remote;
        var on = IsKnownOutsideMode(remote.ConnectionMode);
        // The Tuvima address is in use only while the built-in secure connection is on; a person's own tunnel or Tailscale is not brokered by Tuvima ID.
        // It also needs the server to be linked to Tuvima ID: an owner who opens their own port without Tuvima ID signs in with a name and password (spec sign-in-without-email).
        var tuvimaIdOnly = on && remote.BuiltInHttps && IsLinkedToTuvimaId();
        lock (_gate)
        {
            _cachedOn = on;
            _cachedTuvimaIdOnly = tuvimaIdOnly;
            _cachedAt = _time.GetTimestamp();
            _hasCache = true;
        }

        return (on, tuvimaIdOnly);
    }

    /// <inheritdoc />
    public void Invalidate()
    {
        lock (_gate)
        {
            _hasCache = false;
        }
    }

    // Read at most once per CacheLifetime, and only for outside requests. A failed read counts as not linked, so a store problem never locks the owner out.
    private bool IsLinkedToTuvimaId()
    {
        try
        {
            return tuvimaIdLink.GetAsync().GetAwaiter().GetResult() is { IsLinked: true };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false; // Best effort: the password rules still protect outside sign-ins.
        }
    }

    private static bool IsKnownOutsideMode(string? mode) => mode?.Trim().ToLowerInvariant() is
        NetworkConnectionModes.Tailscale or NetworkConnectionModes.DirectOnly or NetworkConnectionModes.Custom;
}
