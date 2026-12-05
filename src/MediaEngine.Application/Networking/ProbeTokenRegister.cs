namespace MediaEngine.Application.Networking;

/// <summary>
/// The check words Tuvima ID's outside check may ask this server for (contract section 8). The Dashboard's secure address answers
/// <c>/.well-known/tuvima-probe/&lt;token&gt;</c> with the word, but only for a word this server asked for within the last few minutes;
/// any other word is a plain "not found", so the address reveals nothing to anyone else.
/// </summary>
public sealed class ProbeTokenRegister(TimeProvider time)
{
    private const int MaxKept = 8;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(20);

    private readonly object _gate = new();
    private readonly List<(string Token, DateTimeOffset At)> _tokens = [];

    public void Add(string token)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            _tokens.RemoveAll(entry => now - entry.At > Lifetime);
            _tokens.Add((token, now));
            while (_tokens.Count > MaxKept)
            {
                _tokens.RemoveAt(0);
            }
        }
    }

    /// <summary>True when <paramref name="token"/> was asked for lately. The comparison does not stop at the first different character.</summary>
    public bool IsExpected(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        lock (_gate)
        {
            var now = time.GetUtcNow();
            var found = false;
            var candidate = System.Text.Encoding.UTF8.GetBytes(token);
            foreach (var (kept, at) in _tokens)
            {
                if (now - at <= Lifetime
                    && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(kept), candidate))
                {
                    found = true;
                }
            }

            return found;
        }
    }
}
