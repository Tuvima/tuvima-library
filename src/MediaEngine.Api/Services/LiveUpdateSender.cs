using System.Threading.Channels;
using MediaEngine.Api.Realtime;
using MediaEngine.Domain;
using Microsoft.AspNetCore.SignalR;

namespace MediaEngine.Api.Services;

/// <summary>Limits for <see cref="LiveUpdateSender"/>. The defaults are what the Engine runs with.</summary>
public sealed record LiveUpdateSenderOptions
{
    /// <summary>
    /// How many live updates may wait for one screen. When the list is full the oldest waiting progress update is dropped and counted.
    /// When none of the waiting updates is progress, the oldest non-progress update is dropped instead (counted separately and logged),
    /// so the list stays bounded even for a screen that has stopped reading. These are live pushes only: the lasting event record is
    /// written before the push and is never on this list.
    /// </summary>
    public int QueueCapacity { get; init; } = 256;

    /// <summary>The longest one permission check plus send may take before that one update is given up on.</summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The most updates delivered under one permission decision (see the permission rule on <see cref="LiveUpdateSender"/>).</summary>
    public int MaxBatchSize { get; init; } = 32;
}

/// <summary>
/// Sends live updates to connected Dashboard screens in the background, so the code that raised the update (ingestion, a save)
/// never waits on a slow screen. <see cref="Publish{TPayload}"/> only puts the update on each screen's own waiting list and returns;
/// one worker per connection then checks permission and sends, one update at a time, in the order the updates were published.
///
/// <para><b>Order.</b> Updates to any one connection are sent strictly in publish order. Different connections never wait on each other.</para>
///
/// <para><b>Permission rule.</b> Permission is decided by <see cref="IIntercomAudienceAuthorizer"/> inside the worker, never on the
/// caller's path. A worker takes every update waiting for its connection (at most <see cref="LiveUpdateSenderOptions.MaxBatchSize"/>)
/// as one batch and decides each update as follows. An event listed in <see cref="IntercomAudienceAuthorizer.VaultFreeEvents"/>
/// (counts, state and provider health; the decision depends only on who is watching, never on the payload) is checked once per
/// connection and event name for the batch. Every other event is checked for each update, because what it names (an item, a path)
/// decides who may see it. The check always runs again for the next batch. So an update published after a permission was revoked is
/// never delivered: it can only sit in a batch whose check runs after the revocation. The one overlap is updates published
/// before the revocation and already waiting in the batch being delivered, bounded by the batch size. A failed or timed-out check
/// sends nothing (it fails closed).</para>
///
/// <para><b>Full list.</b> Each connection holds at most <see cref="LiveUpdateSenderOptions.QueueCapacity"/> updates. When the list is
/// full the oldest waiting progress update is dropped and counted in <see cref="DroppedProgressCount"/> (a new progress update is
/// itself the one dropped when none is waiting). Only when nothing waiting is progress is the oldest other update dropped, counted in
/// <see cref="DroppedOtherCount"/>. The lasting event record is never on these lists: the publisher writes it before calling here.</para>
///
/// <para><b>Shutdown.</b> Disposing stops every worker, drops what is still waiting and waits a short, bounded time. Publishing
/// after (or during) shutdown does nothing and neither throws nor waits.</para>
/// </summary>
public sealed class LiveUpdateSender : IAsyncDisposable, IDisposable
{
    // Updates whose number or state is replaced by the next one; safe to drop when a screen cannot keep up.
    private static readonly HashSet<string> ProgressEvents = new(StringComparer.Ordinal)
    {
        SignalREvents.IngestionItemProgress,
        SignalREvents.IngestionQueueProgress,
        SignalREvents.ModelDownloadProgress,
        SignalREvents.UniverseEnrichmentProgress,
        SignalREvents.RetagSweepProgress,
        SignalREvents.InitialSweepProgress,
        SignalREvents.ProviderActivity,
    };

    private static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(2);

    private readonly IHubContext<Intercom> _hub;
    private readonly IntercomAudienceRegistry _audiences;
    private readonly IIntercomAudienceAuthorizer _authorization;
    private readonly ILogger<LiveUpdateSender> _logger;
    private readonly LiveUpdateSenderOptions _options;
    private readonly object _pumpGate = new();
    private readonly Dictionary<string, ConnectionPump> _pumps = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private long _droppedProgress;
    private long _droppedOther;
    private int _disposed;

    public LiveUpdateSender(
        IHubContext<Intercom> hub,
        IntercomAudienceRegistry audiences,
        IIntercomAudienceAuthorizer authorization,
        ILogger<LiveUpdateSender> logger,
        LiveUpdateSenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(audiences);
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);
        if (options.QueueCapacity < 1 || options.MaxBatchSize < 1 || options.SendTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Queue capacity, batch size and send timeout must be positive.");
        }

        _hub = hub;
        _audiences = audiences;
        _authorization = authorization;
        _logger = logger;
        _options = options;
    }

    /// <summary>Progress updates dropped because a connection's list was full.</summary>
    public long DroppedProgressCount => Interlocked.Read(ref _droppedProgress);

    /// <summary>Non-progress updates dropped because a connection's list was full of non-progress updates.</summary>
    public long DroppedOtherCount => Interlocked.Read(ref _droppedOther);

    /// <summary>How many connections currently have a worker (for tests and diagnostics).</summary>
    public int ActiveConnectionCount
    {
        get
        {
            lock (_pumpGate)
            {
                return _pumps.Count;
            }
        }
    }

    /// <summary>
    /// Queues <paramref name="payload"/> for every connected screen and returns at once. Never throws and never waits on a screen.
    /// </summary>
    public void Publish<TPayload>(string eventName, TPayload payload) where TPayload : notnull
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var update = new LiveUpdate(
            eventName,
            ProgressEvents.Contains(eventName),
            !IntercomAudienceAuthorizer.VaultFreeEvents.ContainsKey(eventName),
            (connection, ct) => _authorization.CanReceiveAsync(connection, eventName, payload, ct),
            (connectionId, ct) => _hub.Clients.Client(connectionId).SendAsync(eventName, payload, ct));

        // The registry is read, stale workers are stopped and new workers are created all under one lock, so a snapshot can never
        // be older than the changes made by another publish: a worker created for a newly connected screen cannot be stopped by a
        // snapshot that was taken before that screen connected, and one connection never has two workers.
        lock (_pumpGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            var connections = _audiences.Snapshot();
            Prune(connections);
            foreach (var connection in connections)
            {
                // A changed registry entry or a worker that ended unexpectedly is replaced; the old one is stopped first.
                if (_pumps.TryGetValue(connection.ConnectionId, out var pump) && (pump.Connection != connection || pump.IsStopped))
                {
                    pump.Stop();
                    _pumps.Remove(connection.ConnectionId);
                    pump = null;
                }

                if (pump is null)
                {
                    pump = new ConnectionPump(this, connection);
                    _pumps[connection.ConnectionId] = pump;
                }

                pump.Enqueue(update);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        var workers = StopWorkers();
        if (workers is null)
        {
            return;
        }

        try
        {
            await Task.WhenAll(workers).WaitAsync(ShutdownWait).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Live update workers did not stop within {Seconds} seconds at shutdown.", ShutdownWait.TotalSeconds);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "A live update worker ended with an error at shutdown.");
        }
        finally
        {
            _stopping.Dispose();
        }
    }

    /// <summary>Synchronous form for containers that dispose singletons without awaiting; waits no longer than the async form.</summary>
    public void Dispose()
    {
        var workers = StopWorkers();
        if (workers is null)
        {
            return;
        }

        try
        {
            if (!Task.WaitAll(workers.ToArray(), ShutdownWait))
            {
                _logger.LogWarning("Live update workers did not stop within {Seconds} seconds at shutdown.", ShutdownWait.TotalSeconds);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "A live update worker ended with an error at shutdown.");
        }
        finally
        {
            _stopping.Dispose();
        }
    }

    // Marks the sender stopped and stops every worker. Returns null when it was already stopped.
    private List<Task>? StopWorkers()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return null;
        }

        try
        {
            _stopping.Cancel();
        }
        catch (Exception exception)
        {
            // A cancellation callback threw; the workers are stopped by their own flags below regardless.
            _logger.LogWarning(exception, "Live update sender stop callbacks failed.");
        }

        var workers = new List<Task>();
        lock (_pumpGate)
        {
            foreach (var pump in _pumps.Values)
            {
                pump.Stop();
                workers.Add(pump.Worker);
            }

            _pumps.Clear();
        }

        return workers;
    }

    // Must be called with _pumpGate held.
    private void Prune(IReadOnlyList<IntercomAudienceConnection> connections)
    {
        if (_pumps.Count == 0)
        {
            return;
        }

        var live = new HashSet<string>(connections.Select(connection => connection.ConnectionId), StringComparer.Ordinal);
        foreach (var id in _pumps.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            _pumps[id].Stop();
            _pumps.Remove(id);
        }
    }

    private sealed record LiveUpdate(
        string EventName,
        bool IsProgress,
        bool DecisionDependsOnPayload,
        Func<IntercomAudienceConnection, CancellationToken, ValueTask<bool>> Authorize,
        Func<string, CancellationToken, Task> Send);

    /// <summary>One connection's ordered waiting list and the worker that drains it.</summary>
    private sealed class ConnectionPump
    {
        private readonly LiveUpdateSender _owner;
        private readonly object _gate = new();
        private readonly LinkedList<LiveUpdate> _waiting = new();
        // A one-slot wake-up channel: the list itself is a lock-guarded linked list because a full list must drop the oldest
        // progress update, which a plain bounded channel cannot pick.
        private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
        private readonly CancellationTokenSource _cancel;
        private bool _stopped;
        private bool _cancelDisposed;
        private long _dropsLogged;

        public ConnectionPump(LiveUpdateSender owner, IntercomAudienceConnection connection)
        {
            _owner = owner;
            Connection = connection;
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(owner._stopping.Token);
            Worker = Task.Run(RunAsync);
        }

        public IntercomAudienceConnection Connection { get; }

        public Task Worker { get; }

        /// <summary>True once stopped, or once the worker ended for any reason; such a worker accepts nothing and is replaced.</summary>
        public bool IsStopped
        {
            get
            {
                lock (_gate)
                {
                    return _stopped;
                }
            }
        }

        public void Enqueue(LiveUpdate update)
        {
            lock (_gate)
            {
                if (_stopped)
                {
                    return;
                }

                if (_waiting.Count >= _owner._options.QueueCapacity && !MakeRoom(update))
                {
                    return;
                }

                _waiting.AddLast(update);
            }

            _wake.Writer.TryWrite(true);
        }

        public void Stop()
        {
            lock (_gate)
            {
                _stopped = true;
                _waiting.Clear();
                if (!_cancelDisposed)
                {
                    try
                    {
                        _cancel.Cancel();
                    }
                    catch (Exception exception)
                    {
                        // A cancellation callback threw; the worker also ends because the wake channel is completed below.
                        _owner._logger.LogWarning(exception, "Live update worker for {ConnectionId} could not be cancelled cleanly.", Connection.ConnectionId);
                    }
                }
            }

            _wake.Writer.TryComplete();
        }

        // Called under the lock with a full list. Returns false when the new update is itself the one dropped.
        private bool MakeRoom(LiveUpdate incoming)
        {
            for (var node = _waiting.First; node is not null; node = node.Next)
            {
                if (node.Value.IsProgress)
                {
                    _waiting.Remove(node);
                    CountDrop(progress: true, node.Value.EventName);
                    return true;
                }
            }

            if (incoming.IsProgress)
            {
                CountDrop(progress: true, incoming.EventName);
                return false;
            }

            var oldest = _waiting.First!;
            _waiting.RemoveFirst();
            CountDrop(progress: false, oldest.Value.EventName);
            return true;
        }

        private void CountDrop(bool progress, string eventName)
        {
            var total = progress
                ? Interlocked.Increment(ref _owner._droppedProgress)
                : Interlocked.Increment(ref _owner._droppedOther);
            // Log the first drop on a connection and then every hundredth, so a stuck screen cannot flood the log.
            if (_dropsLogged++ % 100 == 0)
            {
                _owner._logger.LogWarning(
                    "Live update list for {ConnectionId} is full; dropped a {Kind} update ({EventName}). Total dropped so far: {Total}.",
                    Connection.ConnectionId, progress ? "progress" : "non-progress", eventName, total);
            }
        }

        private async Task RunAsync()
        {
            var token = _cancel.Token;
            try
            {
                while (await _wake.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    _wake.Reader.TryRead(out _);
                    while (true)
                    {
                        var batch = TakeBatch();
                        if (batch.Count == 0)
                        {
                            break;
                        }

                        await DeliverAsync(batch, token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped by shutdown or because the connection went away: nothing left to deliver.
            }
            catch (Exception exception)
            {
                // Anything that gets here ends the worker; the finally block marks the pump stopped so the next publish replaces it.
                _owner._logger.LogError(exception, "Live update worker for {ConnectionId} stopped unexpectedly.", Connection.ConnectionId);
            }
            finally
            {
                lock (_gate)
                {
                    _stopped = true;
                    _waiting.Clear();
                    _cancelDisposed = true;
                    _cancel.Dispose();
                }

                _wake.Writer.TryComplete();
            }
        }

        private List<LiveUpdate> TakeBatch()
        {
            var batch = new List<LiveUpdate>();
            lock (_gate)
            {
                while (batch.Count < _owner._options.MaxBatchSize && _waiting.First is { } first)
                {
                    batch.Add(first.Value);
                    _waiting.RemoveFirst();
                }
            }

            return batch;
        }

        private async Task DeliverAsync(List<LiveUpdate> batch, CancellationToken stopToken)
        {
            // One decision per event name for this batch, for events whose decision does not depend on the payload.
            var decided = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var update in batch)
            {
                stopToken.ThrowIfCancellationRequested();
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                    timeout.CancelAfter(_owner._options.SendTimeout);

                    bool allowed;
                    if (!update.DecisionDependsOnPayload && decided.TryGetValue(update.EventName, out var reused))
                    {
                        allowed = reused;
                    }
                    else
                    {
                        allowed = await update.Authorize(Connection, timeout.Token).ConfigureAwait(false);
                        if (!update.DecisionDependsOnPayload)
                        {
                            decided[update.EventName] = allowed;
                        }
                    }

                    if (allowed)
                    {
                        await update.Send(Connection.ConnectionId, timeout.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // A failed or timed-out check or send gives up on this one update only (nothing is sent when the check fails).
                    _owner._logger.LogWarning(exception, "Dashboard event delivery failed for {EventName} on {ConnectionId}.",
                        update.EventName, Connection.ConnectionId);
                }
            }
        }
    }
}
