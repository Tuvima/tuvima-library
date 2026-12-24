namespace MediaEngine.Application.Enrichment.WorldDrafts;

// Persisted attempt IDs prevent replay. This lease only bounds concurrency and signals cancellation.
internal sealed class WorldDraftFlight
{
    private readonly object _sync = new();
    private Lease? _active;

    internal Lease? Begin(Guid attempt, CancellationToken token)
    {
        lock (_sync)
        {
            if (_active != null)
            {
                return null;
            }

            return _active = new Lease(this, attempt, CancellationTokenSource.CreateLinkedTokenSource(token));
        }
    }

    internal bool Owns(Guid attempt)
    {
        lock (_sync)
        {
            return _active?.Attempt == attempt;
        }
    }

    internal void Cancel(Guid attempt)
    {
        lock (_sync)
        {
            if (_active?.Attempt == attempt)
            {
                _ = _active.Source.CancelAsync();
            }
        }
    }

    internal sealed class Lease(WorldDraftFlight owner, Guid attempt, CancellationTokenSource source) : IDisposable
    {
        internal Guid Attempt => attempt;
        internal CancellationTokenSource Source => source;
        internal CancellationToken Token => source.Token;

        public void Dispose()
        {
            lock (owner._sync)
            {
                if (owner._active == this)
                {
                    owner._active = null;
                }

                source.Dispose();
            }
        }
    }
}
