using System.Collections.Concurrent;
using MediaEngine.Api.Realtime;
using MediaEngine.Api.Services;
using MediaEngine.Contracts.Ingestion;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

public sealed class LiveUpdateSenderTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task PublishAsync_WithOneSlowConnection_ReturnsWithoutWaitingForIt()
    {
        var audiences = Audience("slow", "fast");
        var clients = new SpyHubClients();
        var gate = clients.Hold("slow");
        await using var sender = Sender(clients, audiences, new SpyAuthorizer());
        var publisher = new SignalREventPublisher(sender, new CountingProjection().Publisher, NullLogger<SignalREventPublisher>.Instance, new RecordingActivityRunRecorder());

        var publish = publisher.PublishAsync(SignalREvents.IngestionStarted, Started("/media/a.mkv"));
        var finished = await Task.WhenAny(publish, Task.Delay(TimeSpan.FromSeconds(3)));

        try
        {
            Assert.Same(publish, finished);
            await WaitUntil(() => clients.Delivered("fast").Count == 1);
            Assert.Empty(clients.Delivered("slow"));
        }
        finally
        {
            gate.TrySetResult();
        }
    }

    [Fact]
    public async Task Publish_ManyUpdates_ArriveAtEachConnectionInTheOrderSent()
    {
        var audiences = Audience("one", "two");
        var clients = new SpyHubClients();
        await using var sender = Sender(clients, audiences, new SpyAuthorizer());

        for (var i = 0; i < 100; i++)
        {
            sender.Publish(SignalREvents.IngestionStarted, Started($"/media/{i:000}.mkv"));
        }

        await WaitUntil(() => clients.Delivered("one").Count == 100 && clients.Delivered("two").Count == 100);
        var expected = Enumerable.Range(0, 100).Select(i => $"/media/{i:000}.mkv").ToArray();
        Assert.Equal(expected, clients.Delivered("one").Select(Path));
        Assert.Equal(expected, clients.Delivered("two").Select(Path));
    }

    [Fact]
    public async Task Publish_AfterAConnectionLosesPermission_StopsDeliveringToItAtTheNextUpdate()
    {
        var audiences = Audience("stays", "revoked");
        var clients = new SpyHubClients();
        var authorizer = new SpyAuthorizer();
        await using var sender = Sender(clients, audiences, authorizer);

        sender.Publish(SignalREvents.IngestionStarted, Started("/media/before.mkv"));
        await WaitUntil(() => clients.Delivered("revoked").Count == 1 && clients.Delivered("stays").Count == 1);

        authorizer.Deny("revoked");
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/after.mkv"));

        await WaitUntil(() => clients.Delivered("stays").Count == 2 && authorizer.Checks("revoked") == 2);
        await Task.Delay(200);
        Assert.Equal(["/media/before.mkv"], clients.Delivered("revoked").Select(Path));
    }

    [Fact]
    public async Task Publish_AfterAConnectionLosesPermissionMidBatch_NothingPublishedAfterwardIsDelivered()
    {
        var audiences = Audience("revoked");
        var clients = new SpyHubClients();
        var gate = clients.Hold("revoked");
        var authorizer = new SpyAuthorizer();
        await using var sender = Sender(clients, audiences, authorizer);

        sender.Publish(SignalREvents.IngestionQueueProgress, new IngestionQueueProgressDto { State = "working" });
        await WaitUntil(() => clients.Entered("revoked") == 1);
        authorizer.Deny("revoked");
        sender.Publish(SignalREvents.IngestionQueueProgress, new IngestionQueueProgressDto { State = "working", FilesDone = 1 });
        gate.TrySetResult();

        await WaitUntil(() => authorizer.Checks("revoked") == 2);
        await Task.Delay(200);
        Assert.Single(clients.Delivered("revoked"));
    }

    [Fact]
    public async Task Publish_ClassifiedEvents_AreCheckedForEveryUpdate()
    {
        var audiences = Audience("only");
        var clients = new SpyHubClients();
        var authorizer = new SpyAuthorizer();
        await using var sender = Sender(clients, audiences, authorizer);

        for (var i = 0; i < 5; i++)
        {
            sender.Publish(SignalREvents.IngestionStarted, Started($"/media/{i}.mkv"));
        }

        await WaitUntil(() => clients.Delivered("only").Count == 5);
        Assert.Equal(5, authorizer.Checks("only"));
    }

    [Fact]
    public async Task Publish_PayloadIndependentEvents_AreCheckedOncePerConnectionAndEventForEachBatch()
    {
        var audiences = Audience("only");
        var clients = new SpyHubClients();
        var gate = clients.Hold("only");
        var authorizer = new SpyAuthorizer();
        await using var sender = Sender(clients, audiences, authorizer);

        sender.Publish(SignalREvents.IngestionQueueProgress, new IngestionQueueProgressDto { State = "working" });
        await WaitUntil(() => clients.Entered("only") == 1);
        for (var i = 1; i <= 20; i++)
        {
            sender.Publish(SignalREvents.IngestionQueueProgress, new IngestionQueueProgressDto { State = "working", FilesDone = i });
        }

        gate.TrySetResult();
        await WaitUntil(() => clients.Delivered("only").Count == 21);

        // One check for the first update, one for the 20 that waited together as the next batch.
        Assert.Equal(2, authorizer.Checks("only"));
    }

    [Fact]
    public async Task Publish_WhenAConnectionsListIsFull_DropsAndCountsTheOldestProgressUpdateAndKeepsOtherUpdates()
    {
        var audiences = Audience("busy");
        var clients = new SpyHubClients();
        var gate = clients.Hold("busy");
        await using var sender = Sender(clients, audiences, new SpyAuthorizer(), capacity: 3);

        sender.Publish(SignalREvents.IngestionStarted, Started("/in-flight.mkv"));
        await WaitUntil(() => clients.Entered("busy") == 1);
        sender.Publish(SignalREvents.IngestionStarted, Started("/first.mkv"));
        sender.Publish(SignalREvents.IngestionQueueProgress, new IngestionQueueProgressDto { State = "working", FilesDone = 1 });
        sender.Publish(SignalREvents.IngestionQueueProgress, new IngestionQueueProgressDto { State = "working", FilesDone = 2 });
        sender.Publish(SignalREvents.IngestionStarted, Started("/second.mkv"));
        sender.Publish(SignalREvents.IngestionQueueProgress, new IngestionQueueProgressDto { State = "working", FilesDone = 3 });

        Assert.Equal(2, sender.DroppedProgressCount);
        Assert.Equal(0, sender.DroppedOtherCount);

        gate.TrySetResult();
        await WaitUntil(() => clients.Delivered("busy").Count == 4);
        await Task.Delay(100);

        var delivered = clients.Delivered("busy");
        Assert.Equal(4, delivered.Count);
        Assert.Equal("/in-flight.mkv", Path(delivered[0]));
        Assert.Equal("/first.mkv", Path(delivered[1]));
        Assert.Equal("/second.mkv", Path(delivered[2]));
        Assert.Equal(3, Assert.IsType<IngestionQueueProgressDto>(delivered[3].Payload).FilesDone);
    }

    [Fact]
    public async Task Publish_WhenAConnectionsListHoldsOnlyOtherUpdates_DropsAndCountsTheOldestOne()
    {
        var audiences = Audience("busy");
        var clients = new SpyHubClients();
        var gate = clients.Hold("busy");
        await using var sender = Sender(clients, audiences, new SpyAuthorizer(), capacity: 2);

        sender.Publish(SignalREvents.IngestionStarted, Started("/in-flight.mkv"));
        await WaitUntil(() => clients.Entered("busy") == 1);
        sender.Publish(SignalREvents.IngestionStarted, Started("/a.mkv"));
        sender.Publish(SignalREvents.IngestionStarted, Started("/b.mkv"));
        sender.Publish(SignalREvents.IngestionStarted, Started("/c.mkv"));

        Assert.Equal(0, sender.DroppedProgressCount);
        Assert.Equal(1, sender.DroppedOtherCount);

        gate.TrySetResult();
        await WaitUntil(() => clients.Delivered("busy").Count == 3);
        Assert.Equal(["/in-flight.mkv", "/b.mkv", "/c.mkv"], clients.Delivered("busy").Select(Path));
    }

    [Fact]
    public async Task PublishAsync_WhenTheListIsFull_StillWritesTheLastingEventRecordBeforeReturning()
    {
        var audiences = Audience("busy");
        var clients = new SpyHubClients();
        clients.Hold("busy");
        var producer = new CountingProjection();
        await using var sender = Sender(clients, audiences, new SpyAuthorizer(), capacity: 1);
        var publisher = new SignalREventPublisher(sender, producer.Publisher, NullLogger<SignalREventPublisher>.Instance, new RecordingActivityRunRecorder());

        for (var i = 0; i < 20; i++)
        {
            await publisher.PublishAsync(SignalREvents.IngestionStarted, Started($"/media/{i}.mkv"));
        }

        Assert.Equal(20, producer.Count);
        Assert.True(sender.DroppedOtherCount > 0);
    }

    [Fact]
    public async Task DisposeAsync_WithAConnectionStuckInASend_DoesNotHangAndLaterPublishesDoNothing()
    {
        var audiences = Audience("stuck");
        var clients = new SpyHubClients();
        clients.Hold("stuck");
        var sender = Sender(clients, audiences, new SpyAuthorizer());
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/a.mkv"));
        await WaitUntil(() => clients.Entered("stuck") == 1);

        var dispose = sender.DisposeAsync().AsTask();
        Assert.Same(dispose, await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromSeconds(5))));

        var exception = Record.Exception(() => sender.Publish(SignalREvents.IngestionStarted, Started("/media/b.mkv")));
        Assert.Null(exception);
        Assert.Equal(0, sender.ActiveConnectionCount);
    }

    [Fact]
    public async Task DisposeAsync_WithASendThatIgnoresCancellation_ReturnsAfterTheShortShutdownWait()
    {
        var audiences = Audience("deaf");
        var clients = new SpyHubClients { IgnoreCancellation = true };
        var gate = clients.Hold("deaf");
        var sender = Sender(clients, audiences, new SpyAuthorizer());
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/a.mkv"));
        await WaitUntil(() => clients.Entered("deaf") == 1);

        try
        {
            var dispose = sender.DisposeAsync().AsTask();
            Assert.Same(dispose, await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromSeconds(6))));
            await dispose;
        }
        finally
        {
            gate.TrySetResult();
        }
    }

    [Fact]
    public async Task Publish_ToAConnectionThatDisconnected_StopsItsWorker()
    {
        var audiences = Audience("stays", "leaves");
        var clients = new SpyHubClients();
        await using var sender = Sender(clients, audiences, new SpyAuthorizer());
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/a.mkv"));
        await WaitUntil(() => clients.Delivered("leaves").Count == 1 && clients.Delivered("stays").Count == 1);

        audiences.Remove("leaves");
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/b.mkv"));

        Assert.Equal(1, sender.ActiveConnectionCount);
        await WaitUntil(() => clients.Delivered("stays").Count == 2);
        Assert.Single(clients.Delivered("leaves"));
    }

    [Fact]
    public async Task Publish_WhenSendingToOneConnectionFails_StillDeliversToTheOthersAndLaterUpdates()
    {
        var audiences = Audience("failed", "healthy");
        var clients = new SpyHubClients();
        clients.Fail("failed");
        await using var sender = Sender(clients, audiences, new SpyAuthorizer());

        sender.Publish(SignalREvents.IngestionStarted, Started("/media/a.mkv"));
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/b.mkv"));

        await WaitUntil(() => clients.Delivered("healthy").Count == 2 && clients.Entered("failed") == 2);
    }

    [Fact]
    public async Task Publish_WhenThePermissionCheckThrows_SendsNothingToThatConnectionAndNothingElseIsAffected()
    {
        var audiences = Audience("broken", "healthy");
        var clients = new SpyHubClients();
        var authorizer = new SpyAuthorizer();
        authorizer.Throw("broken");
        await using var sender = Sender(clients, audiences, authorizer);

        sender.Publish(SignalREvents.IngestionStarted, Started("/media/a.mkv"));
        await WaitUntil(() => clients.Delivered("healthy").Count == 1 && authorizer.Checks("broken") == 1);
        await Task.Delay(100);
        Assert.Empty(clients.Delivered("broken"));
        Assert.Equal(0, clients.Entered("broken"));

        // The worker survives the failure: once the check works again, later updates arrive.
        authorizer.StopThrowing("broken");
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/b.mkv"));
        await WaitUntil(() => clients.Delivered("broken").Count == 1 && clients.Delivered("healthy").Count == 2);
        Assert.Equal(["/media/b.mkv"], clients.Delivered("broken").Select(Path));
    }

    [Fact]
    public async Task Publish_WhenThePermissionCheckTimesOut_SendsNothingToThatConnection()
    {
        var audiences = Audience("hung", "healthy");
        var clients = new SpyHubClients();
        var authorizer = new SpyAuthorizer();
        authorizer.Hang("hung");
        await using var sender = Sender(clients, audiences, authorizer, sendTimeout: TimeSpan.FromMilliseconds(150));

        sender.Publish(SignalREvents.IngestionStarted, Started("/media/a.mkv"));
        await WaitUntil(() => clients.Delivered("healthy").Count == 1 && authorizer.TimedOut("hung") == 1);
        Assert.Empty(clients.Delivered("hung"));
        Assert.Equal(0, clients.Entered("hung"));

        authorizer.StopHanging("hung");
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/b.mkv"));
        await WaitUntil(() => clients.Delivered("hung").Count == 1);
    }

    [Fact]
    public async Task Publish_WhenTheRegistryEntryForAConnectionChanged_StopsTheOldWorkerAndStartsANewOne()
    {
        var audiences = new IntercomAudienceRegistry();
        audiences.Add(new("screen", Guid.NewGuid(), Guid.NewGuid()));
        var clients = new SpyHubClients();
        var gate = clients.Hold("screen");
        await using var sender = Sender(clients, audiences, new SpyAuthorizer());

        sender.Publish(SignalREvents.IngestionStarted, Started("/media/old.mkv"));
        await WaitUntil(() => clients.Entered("screen") == 1);

        // The same connection id is registered again for another session: the old worker (stuck in a send) must be stopped.
        audiences.Add(new("screen", Guid.NewGuid(), Guid.NewGuid()));
        sender.Publish(SignalREvents.IngestionStarted, Started("/media/new.mkv"));

        await WaitUntil(() => clients.Cancelled("screen") == 1);
        Assert.Equal(1, sender.ActiveConnectionCount);
        gate.TrySetResult();
        await WaitUntil(() => clients.Delivered("screen").Count == 1);
        await Task.Delay(100);
        Assert.Equal(["/media/new.mkv"], clients.Delivered("screen").Select(Path));
    }

    [Fact]
    public async Task Publish_WhileNewScreensConnectAndOtherPublishesRun_NeverLosesAnUpdateForANewlyConnectedScreen()
    {
        var audiences = new IntercomAudienceRegistry();
        var clients = new SpyHubClients();
        // A list large enough that the full-list drop policy never applies: this test is about connect and publish interleaving.
        await using var sender = Sender(clients, audiences, new SpyAuthorizer(), capacity: 100_000);
        using var stop = new CancellationTokenSource();
        var background = Task.Run(() =>
        {
            var n = 0;
            while (!stop.IsCancellationRequested)
            {
                sender.Publish(SignalREvents.IngestionStarted, Started($"/background/{n++}.mkv"));
                Thread.Sleep(1);
            }
        });

        try
        {
            for (var i = 0; i < 100; i++)
            {
                audiences.Add(new($"screen-{i}", Guid.NewGuid(), Guid.NewGuid()));
                // Published after the screen connected: that screen must receive it, however the other thread's publishes interleave.
                sender.Publish(SignalREvents.IngestionStarted, Started($"/marker/{i}.mkv"));
            }

            await WaitUntil(() => Enumerable.Range(0, 100).All(i =>
                clients.Delivered($"screen-{i}").Count(d => Path(d) == $"/marker/{i}.mkv") == 1));
        }
        finally
        {
            stop.Cancel();
            await background;
        }

        // Each screen's own updates stay in publish order: the background numbers it saw only ever go up.
        foreach (var i in Enumerable.Range(0, 100))
        {
            var numbers = clients.Delivered($"screen-{i}").Select(Path)
                .Where(path => path.StartsWith("/background/", StringComparison.Ordinal))
                .Select(path => int.Parse(path["/background/".Length..^".mkv".Length])).ToList();
            Assert.Equal(numbers.Order().ToList(), numbers);
        }
    }

    private static LiveUpdateSender Sender(SpyHubClients clients, IntercomAudienceRegistry audiences, SpyAuthorizer authorizer,
        int capacity = 256, TimeSpan? sendTimeout = null) =>
        new(new SpyHub(clients), audiences, authorizer, NullLogger<LiveUpdateSender>.Instance,
            new LiveUpdateSenderOptions { QueueCapacity = capacity, SendTimeout = sendTimeout ?? TimeSpan.FromSeconds(30) });

    private static IntercomAudienceRegistry Audience(params string[] connectionIds)
    {
        var audiences = new IntercomAudienceRegistry();
        foreach (var id in connectionIds)
        {
            audiences.Add(new(id, Guid.NewGuid(), Guid.NewGuid()));
        }

        return audiences;
    }

    private static IngestionStartedEvent Started(string path) => new(path, DateTimeOffset.UtcNow);

    private static string Path(Delivery delivery) => Assert.IsType<IngestionStartedEvent>(delivery.Payload).FilePath;

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the expected live updates.");
            await Task.Delay(10);
        }
    }

    private sealed record Delivery(string ConnectionId, string Method, object? Payload);

    private sealed class SpyAuthorizer : IIntercomAudienceAuthorizer
    {
        private readonly ConcurrentDictionary<string, bool> _denied = new();
        private readonly ConcurrentDictionary<string, int> _checks = new();
        private readonly ConcurrentDictionary<string, int> _timedOut = new();
        private readonly ConcurrentDictionary<string, bool> _throwing = new();
        private readonly ConcurrentDictionary<string, bool> _hanging = new();

        public void Deny(string connectionId) => _denied[connectionId] = true;
        public void Throw(string connectionId) => _throwing[connectionId] = true;
        public void StopThrowing(string connectionId) => _throwing.TryRemove(connectionId, out _);
        public void Hang(string connectionId) => _hanging[connectionId] = true;
        public void StopHanging(string connectionId) => _hanging.TryRemove(connectionId, out _);
        public int Checks(string connectionId) => _checks.GetValueOrDefault(connectionId);
        public int TimedOut(string connectionId) => _timedOut.GetValueOrDefault(connectionId);

        public async ValueTask<bool> CanReceiveAsync<T>(IntercomAudienceConnection connection, string eventName,
            T payload, CancellationToken ct = default) where T : notnull
        {
            _checks.AddOrUpdate(connection.ConnectionId, 1, (_, count) => count + 1);
            if (_throwing.ContainsKey(connection.ConnectionId))
            {
                throw new InvalidOperationException("Permission store unavailable");
            }

            if (_hanging.ContainsKey(connection.ConnectionId))
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    _timedOut.AddOrUpdate(connection.ConnectionId, 1, (_, count) => count + 1);
                    throw;
                }
            }

            return !_denied.ContainsKey(connection.ConnectionId);
        }
    }

    private sealed class SpyHub(IHubClients clients) : IHubContext<Intercom>
    {
        public IHubClients Clients => clients;
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class SpyHubClients : IHubClients
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new();
        private readonly ConcurrentDictionary<string, int> _entered = new();
        private readonly ConcurrentDictionary<string, bool> _failing = new();
        private readonly ConcurrentDictionary<string, int> _cancelled = new();
        private readonly ConcurrentQueue<Delivery> _delivered = new();

        public bool IgnoreCancellation { get; init; }

        public TaskCompletionSource Hold(string connectionId) =>
            _gates[connectionId] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Fail(string connectionId) => _failing[connectionId] = true;
        public int Entered(string connectionId) => _entered.GetValueOrDefault(connectionId);
        public int Cancelled(string connectionId) => _cancelled.GetValueOrDefault(connectionId);
        public List<Delivery> Delivered(string connectionId) => _delivered.Where(d => d.ConnectionId == connectionId).ToList();

        public IClientProxy Client(string connectionId) => new SpyClient(this, connectionId);

        private async Task SendAsync(string connectionId, string method, object?[] args, CancellationToken ct)
        {
            _entered.AddOrUpdate(connectionId, 1, (_, count) => count + 1);
            if (_failing.ContainsKey(connectionId))
            {
                throw new IOException("Disconnected test client");
            }

            if (_gates.TryGetValue(connectionId, out var gate))
            {
                try
                {
                    await (IgnoreCancellation ? gate.Task : gate.Task.WaitAsync(ct));
                }
                catch (OperationCanceledException)
                {
                    _cancelled.AddOrUpdate(connectionId, 1, (_, count) => count + 1);
                    throw;
                }
            }

            _delivered.Enqueue(new Delivery(connectionId, method, args.Length > 0 ? args[0] : null));
        }

        private sealed class SpyClient(SpyHubClients owner, string connectionId) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) =>
                owner.SendAsync(connectionId, method, args, cancellationToken);
        }

        public IClientProxy All => throw new NotSupportedException("Unfiltered broadcasts are forbidden.");
        public IClientProxy AllExcept(IReadOnlyList<string> excluded) => throw new NotSupportedException();
        public IClientProxy Clients(IReadOnlyList<string> ids) => throw new NotSupportedException();
        public IClientProxy Group(string name) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string name, IReadOnlyList<string> excluded) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> names) => throw new NotSupportedException();
        public IClientProxy User(string id) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> ids) => throw new NotSupportedException();
    }

    private sealed class CountingProjection
    {
        private readonly CountingProducer _producer = new();

        public CountingProjection()
        {
            Publisher = new MediaEngine.Api.Services.Events.ApplicationEventProjectionPublisher(
                _producer, new NoResource(), NullLogger<MediaEngine.Api.Services.Events.ApplicationEventProjectionPublisher>.Instance,
                new NoVaultPaths());
        }

        public MediaEngine.Api.Services.Events.ApplicationEventProjectionPublisher Publisher { get; }
        public int Count => _producer.Count;
    }

    private sealed class CountingProducer : MediaEngine.Domain.Events.IApplicationEventProducer
    {
        private int _count;
        public int Count => _count;

        public Task PublishAsync(MediaEngine.Domain.Events.ApplicationEventDraft value, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _count);
            return Task.CompletedTask;
        }
    }

    private sealed class NoResource : MediaEngine.Domain.Events.IApplicationEventResourceResolver
    {
        public Task<MediaEngine.Domain.Events.ApplicationEventResourceProvenance?> ResolveAsync(Guid assetId, CancellationToken ct = default) =>
            Task.FromResult<MediaEngine.Domain.Events.ApplicationEventResourceProvenance?>(null);
    }
}
