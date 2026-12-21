using MediaEngine.AI.Connections;
using MediaEngine.AI.Whisper;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class AiFeaturePluginTests
{
    private sealed class DraftTime : TimeProvider
    {
        public DateTimeOffset Time { get; set; } = WorldFixture.Now;
        public override DateTimeOffset GetUtcNow() => Time;
    }

    [Fact]
    public async Task WorldDraftScopeApprovalAndCapabilityExpireWithoutFallback()
    {
        var f = new WorldFixture();
        var clock = new DraftTime();
        var runner = new DraftRun(new AiRoutingRepository(_routingDb), clock);
        var request = f.Request();
        var binding = request.Binding;
        var preview = runner.Preview(request)!;
        foreach (var changed in new[]
        {
            binding with { Model = "other" }, binding with { Destination = Destination.Off },
            binding with { Generation = 2 }, binding with { Connection = "other" },
            binding with { Adapter = "other" }, binding with { Version = 0 }, binding with { Context = 4096 }
        })
        {
            Assert.Null(runner.Preview(request with { Binding = changed, Approved = changed }));
        }
        Assert.NotNull(DraftCapability.Probe(binding, clock.Time, f.Packet, WorldFixture.Empty, WorldFixture.Empty,
            WorldFixture.Empty).Failure);
        Assert.Null(runner.Preview(request with { World = request.World with { ImportFailed = true } }));
        Assert.Null(runner.Preview(request with { Background = true }));
        var calls = 0;
        Task<HostedReply> Send(DraftDelivery delivery, CancellationToken token)
        {
            calls++;
            return Task.FromResult(new HostedReply(WorldFixture.Result(), 0, 0));
        }
        Assert.Null(await runner.ExecuteAsync(preview, () => request with { Grant = Guid.NewGuid() }, Send, default));
        clock.Time = clock.Time.AddMinutes(3);
        Assert.Null(await runner.ExecuteAsync(preview, () => request, Send, default));
        Assert.Equal(0, calls);
        var fresh = runner.Preview(request)!;
        var scope = f.World.Scope with { EvidenceRevision = 99 };
        Assert.Null(await runner.ExecuteAsync(fresh, () => request, (d, t) =>
        {
            request = request with { World = f.World with { Scope = scope } };
            return Send(d, t);
        }, default));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task WorldDraftNoImplicitSharingAndOneActiveRequest()
    {
        var f = new WorldFixture(true);
        var runner = new DraftRun(new AiRoutingRepository(_routingDb), TimeProvider.System);
        var request = f.Request();
        Assert.Null(runner.Preview(request with { PlaybackBusy = true }));
        Assert.Null(runner.Preview(request with { World = f.World with { Administrator = false } }));
        var pending = new TaskCompletionSource<HostedReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = runner.ExecuteAsync(runner.Preview(request)!, () => request, (_, _) => pending.Task, default);
        Assert.Null(await runner.ExecuteAsync(runner.Preview(request)!, () => request,
            (_, _) => throw new Exception("Second dispatch"), default));
        pending.SetResult(new(WorldFixture.Result(), 0, 0));
        var changes = await first;
        Assert.NotNull(changes);
        Assert.DoesNotContain(WorldFixture.Marker, changes.ToString());
        var store = new AiRoutingRepository(_routingDb);
        Assert.Empty((await store.CloudAsync(AiRoutingRepository.Shared, [], default)).Activity);
        Assert.Equal("off", (await store.CompanionAsync(f.World.Scope.Profile, default)).Choice);
        Assert.False(store.TaskRoute("SmartLabeling").Authorized);
    }

    [Fact]
    public async Task WorldDraftRechecksBudgetDisconnectAndUnsentCancellation()
    {
        var f = new WorldFixture(true);
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation("OpenAI");
        var clock = new PriceClock();
        using var client = new HostedAiClient(handler);
        var cloud = new CloudInference(store, client, new TestVault(), clock);
        var id = await SetUpCloud(cloud, "OpenAI");
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("sample", 2, SharedOwner, id, Approved: true), default)).Success);
        handler.Requests.Clear();
        var request = f.Request(HostedBinding(store.CloudKey(SharedOwner, id)!), 3, clock.GetUtcNow());
        var run = new DraftRun(store, clock);
        var preview = Assert.IsType<DraftPreview>(run.Preview(request));
        var calls = 0;
        Task<HostedReply> Send(DraftDelivery d, CancellationToken token) =>
            client.GenerateAsync(d.Prepared!, "simulation", token);

        // Withdraw permission on the post-reservation recheck. Unsent work releases its hold.
        Assert.Null(await run.ExecuteAsync(preview, () => ++calls == 3 ? request with { Approved = null } : request, Send, default));
        Assert.Equal(3, calls);
        Assert.Single((await cloud.OverviewAsync(SharedOwner, default)).Activity);
        var ready = Assert.IsType<DraftPreview>(run.Preview(request));
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("pause", 3, SharedOwner), default)).Success);
        Assert.Null(run.Preview(request with { PayerRevision = 4 }));
        Assert.Null(await run.ExecuteAsync(ready, () => request, Send, default));
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("resume", 4, SharedOwner), default)).Success);
        request = request with { PayerRevision = 5 };
        var after = Assert.IsType<DraftPreview>(run.Preview(request));
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("disconnect", 5, SharedOwner, id, Approved: true), default)).Success);
        Assert.Null(await run.ExecuteAsync(after, () => request, Send, default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task WorldDraftEndToEndHasNoImplicitCompanionOrSharedSideEffects()
    {
        var f = new WorldFixture();
        var store = new AiRoutingRepository(_routingDb);
        var request = f.Request();
        var runner = new DraftRun(store, TimeProvider.System);
        var before = await store.CompanionAsync(f.World.Scope.Profile, default);
        var route = store.Current();
        var count = 0;
        var changes = await runner.ExecuteAsync(runner.Preview(request)!, () => request, (body, _) =>
        {
            count++;
            Assert.Equal(f.Packet.Input.GetRawText(), body.Input.GetRawText());
            return Task.FromResult(new HostedReply(WorldFixture.Result(), 0, 0));
        }, default);
        var review = new DraftReview(f.Packet, request.Binding.Model);
        Assert.True(review.Apply(Assert.IsType<DraftChanges>(changes), [new(0, f.Ship), new(1), new(3, Dismiss: true)],
            f.World.Scope, review.Revision, WorldFixture.Now));
        Assert.Equal(Assert.Single(review.For(f.Holden)), Assert.Single(review.For(f.Ship)));
        Assert.Null(runner.Preview(request));
        Assert.Equal(1, count);
        Assert.Equal(route.Revision, store.Current().Revision);
        Assert.Equal(before.Revision, (await store.CompanionAsync(f.World.Scope.Profile, default)).Revision);
        Assert.Empty((await store.CloudAsync(SharedOwner, [], default)).Activity);
        Assert.True(review.Undo(review.Revision));
        Assert.Empty(review.For(f.Ship));
    }

    [Fact]
    public async Task WorldDraftChangingDefaultOnlyStopsInheritedApproval()
    {
        var f = new WorldFixture();
        var store = new AiRoutingRepository(_routingDb);
        var runner = new DraftRun(store, TimeProvider.System);
        var pinned = f.Request();
        await store.InitializeAsync(false);
        Assert.True(await store.SaveAsync(new("default", store.Current().Revision, "builtin"), null, default));
        var inherited = pinned with { ApprovedDefaultGeneration = store.Current().Generation };
        var preview = Assert.IsType<DraftPreview>(runner.Preview(inherited));
        Assert.True(await store.SaveAsync(new("default", store.Current().Revision, "none"), null, default));
        Assert.Null(await runner.ExecuteAsync(preview, () => inherited, (_, _) => throw new Exception("Stale approval"), default));
        Assert.Null(runner.Preview(inherited));
        Assert.NotNull(runner.Preview(pinned));
    }

    private sealed class AudioDouble : ITemporaryWindow, IAudioTranscriptionService
    {
        public bool Disposed { get; private set; }
        public string Path => WorldFixture.Marker;
        public Action? During { get; set; }
        public int Calls { get; private set; }
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
        public Task<IReadOnlyList<TranscriptionSegment>> TranscribeAsync(string wavFilePath, CancellationToken ct = default)
        {
            Calls++;
            Assert.Equal(Path, wavFilePath);
            During?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<TranscriptionSegment>>([
                new() { Text = "Canterbury", StartMs = 24000, EndMs = 25000, Confidence = 0.99 },
                new() { Text = "Canterbury", StartMs = 89000, EndMs = 95000, Confidence = 0.99 }
            ]);
        }

        public Task<(string LanguageCode, double Confidence)> DetectLanguageAsync(string wavFilePath, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task WorldDraftTemporaryWindowNeverCrossesRecordingOrSurvivesCancellation()
    {
        var initial = new RecordingWindow(Guid.NewGuid(), Guid.NewGuid(), "chapter1", 720000, 90000, 0, 1, true, true);
        var current = initial;
        var speech = new AudioDouble();
        Task<CandidatePosition?> Find(CancellationToken ct = default) => EvidenceWindow.FindAsync(initial, () => current,
            "Canterbury", (_, _) => Task.FromResult<ITemporaryWindow>(speech), speech, ct);
        current = initial with { Installed = false };
        Assert.Null(await Find());
        Assert.Equal(0, speech.Calls);
        current = initial;
        var candidate = Assert.IsType<CandidatePosition>(await Find());
        Assert.Equal(744000L, EvidenceWindow.Confirm(candidate, current, true));
        Assert.Null(EvidenceWindow.Confirm(candidate, current, false));
        Assert.True(speech.Disposed);
        foreach (var change in new[] { initial with { Track = "chapter2" }, initial with { Edition = Guid.NewGuid() },
            initial with { OffsetMs = 123 }, initial with { Generation = 2 }, initial with { Allowed = false },
            initial with { Recording = Guid.NewGuid() } })
        {
            current = initial;
            speech = new AudioDouble { During = () => current = change };
            Assert.Null(await Find());
            Assert.True(speech.Disposed);
            Assert.Null(EvidenceWindow.Confirm(candidate, change, true));
        }

        current = initial;
        using var stop = new CancellationTokenSource();
        speech = new AudioDouble { During = stop.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Find(stop.Token));
        Assert.True(speech.Disposed);
    }
}
