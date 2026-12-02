using System.Collections.Concurrent;

namespace MediaEngine.Application.Music;

/// <summary>Holds the running radios in memory. An idle radio is dropped after the configured hours; the oldest is dropped when there are too many.</summary>
public sealed class RadioSessionStore(MusicRadioConfigurationProvider configuration, TimeProvider clock)
{
    private readonly ConcurrentDictionary<Guid, RadioSession> _sessions = new();

    public int Count => _sessions.Count;

    public void Add(RadioSession session)
    {
        Purge();
        _sessions[session.Id] = session;
        var max = configuration.Current.Radio.MaxSessions;
        while (_sessions.Count > max)
        {
            var oldest = _sessions.Values.OrderBy(candidate => candidate.LastUsedAt).First();
            _sessions.TryRemove(oldest.Id, out _);
        }
    }

    /// <summary>The caller's own radio, or null when it never existed, ended, or belongs to someone else.</summary>
    public RadioSession? Find(Guid sessionId, Guid profileId)
    {
        Purge();
        return _sessions.TryGetValue(sessionId, out var session) && session.ProfileId == profileId ? session : null;
    }

    public bool Remove(Guid sessionId, Guid profileId) =>
        _sessions.TryGetValue(sessionId, out var session) && session.ProfileId == profileId && _sessions.TryRemove(sessionId, out _);

    private void Purge()
    {
        var cutoff = clock.GetUtcNow().AddHours(-configuration.Current.Radio.SessionHours);
        foreach (var pair in _sessions.Where(pair => pair.Value.LastUsedAt < cutoff))
        {
            _sessions.TryRemove(pair.Key, out _);
        }
    }
}
