using System.Collections.Concurrent;

namespace MediaEngine.Web.Services.Integration;

/// <summary>
/// Where the chat pass lives (spec watch-together-v4 D28, contract 14.4). A sign-in with Tuvima ID that asked for <c>rooms</c> gets a pass good for up to 6
/// hours; it is a bearer secret, so it is kept here in this process's memory only, by the Engine session of the browser it belongs to, until its own expiry
/// or until that session signs out. It is never written to the data store, a file, a cookie, an address or a log, and a restart of the Dashboard forgets it
/// (the person signs in again). Nothing here prints a pass: <see cref="ChatPass.ToString"/> hides it.
/// </summary>
public sealed class DashboardChatPassStore
{
    /// <summary>More than this many held passes at once drops the ones that end soonest, so a flood of sign-ins cannot grow memory without bound.</summary>
    private const int MaxHeld = 2000;

    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<Guid, ChatPass> _held = new();

    public DashboardChatPassStore() : this(TimeProvider.System)
    {
    }

    internal DashboardChatPassStore(TimeProvider clock) => _clock = clock;

    /// <summary>A held pass and when it ends.</summary>
    public sealed record ChatPass(string Pass, DateTimeOffset ExpiresAt)
    {
        public override string ToString() => "ChatPass { Pass = (hidden) }";
    }

    /// <summary>Keeps the pass for this session, replacing an earlier one. A blank pass or one that has already ended is not kept.</summary>
    public void Put(Guid sessionId, string pass, DateTimeOffset expiresAt)
    {
        var now = _clock.GetUtcNow();
        if (sessionId == Guid.Empty || string.IsNullOrWhiteSpace(pass) || expiresAt <= now)
        {
            return;
        }

        Purge(now);
        _held[sessionId] = new ChatPass(pass, expiresAt);
    }

    /// <summary>The pass for this session while it is still good. One that has ended is forgotten and not returned.</summary>
    public ChatPass? Get(Guid sessionId)
    {
        if (!_held.TryGetValue(sessionId, out var held))
        {
            return null;
        }

        if (held.ExpiresAt <= _clock.GetUtcNow())
        {
            _held.TryRemove(new KeyValuePair<Guid, ChatPass>(sessionId, held));
            return null;
        }

        return held;
    }

    /// <summary>How many passes are held right now (for tests).</summary>
    internal int HeldCount => _held.Count;

    /// <summary>Forgets this session's pass (sign-out, or a session the Engine no longer knows).</summary>
    public void Remove(Guid sessionId) => _held.TryRemove(sessionId, out _);

    private void Purge(DateTimeOffset now)
    {
        foreach (var ended in _held.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToList())
        {
            _held.TryRemove(ended, out _);
        }

        while (_held.Count >= MaxHeld)
        {
            var soonest = _held.ToArray().OrderBy(pair => pair.Value.ExpiresAt).Select(pair => pair.Key).FirstOrDefault();
            if (soonest == Guid.Empty)
            {
                break;
            }

            _held.TryRemove(soonest, out _);
        }
    }
}
