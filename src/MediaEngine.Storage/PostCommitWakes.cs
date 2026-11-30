namespace MediaEngine.Storage;

/// <summary>
/// Lets code that adds work inside someone else's write (an event recorded in a larger transaction, a file write queued by an edit)
/// say which kind of work it added, without knowing whether the write will commit or who started it. The kinds are collected for the
/// write in progress on this thread and announced on the data store's <see cref="WorkSignal"/> only after the write has committed, so a
/// waiting worker never wakes before the work can be read. A write that fails announces nothing.
/// </summary>
internal static class PostCommitWakes
{
    [ThreadStatic]
    private static List<string>? _keys;

    /// <summary>Notes that the write in progress added work of this kind.</summary>
    internal static void Note(string key)
    {
        _keys ??= [];
        if (!_keys.Contains(key))
        {
            _keys.Add(key);
        }
    }

    /// <summary>Announces what was noted since the write began, and forgets it.</summary>
    internal static void Publish(WorkSignal? signal)
    {
        var keys = _keys;
        _keys = null;
        if (signal is null || keys is null)
        {
            return;
        }

        foreach (var key in keys)
        {
            signal.Raise(key);
        }
    }

    /// <summary>Forgets what was noted (a write that did not commit, or the start of a new one).</summary>
    internal static void Discard() => _keys = null;
}
