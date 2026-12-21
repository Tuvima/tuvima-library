using System.Collections.Concurrent;
using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.Application.Enrichment;
using MediaEngine.Storage;

namespace MediaEngine.Application.WorldDrafts;

internal sealed record DraftBinding(Destination Destination, string Connection, string Model, string Adapter,
    long Generation, int Context, string? Provider = null, string? Owner = null, int Version = DraftContract.Version);

internal sealed record DraftCapability(DraftBinding Binding, DateTimeOffset Tested, string? Failure)
{
    public bool Current(DraftBinding binding, DateTimeOffset now) =>
        Failure == null && Binding == binding && Tested <= now && Tested.AddHours(24) > now;

    // Only invented packets may be used for qualification. No chat-to-draft promotion.
    public static DraftCapability Probe(DraftBinding binding, DateTimeOffset now, DraftPacket sample,
        JsonElement positive, JsonElement empty, JsonElement forbidden)
    {
        string? reason = binding.Destination == Destination.Off ? "Off" :
            string.IsNullOrWhiteSpace(binding.Connection) || string.IsNullOrWhiteSpace(binding.Model) ||
            string.IsNullOrWhiteSpace(binding.Adapter) ? "Missing model" :
            binding.Version != DraftContract.Version ? "Unsupported version" :
            binding.Context < 8192 ? "Short context" :
            DraftContract.Read(sample, positive) is not { Rows.Length: > 0 } good || good.Rows.Any(r => !r.Supported) ||
            DraftContract.Read(sample, empty) is not { Rows.Length: 0, Unresolved.Length: 0 } ||
            DraftContract.Read(sample, forbidden) != null ? "Unsupported structure" : null;
        return new(binding, now, reason);
    }
}

internal sealed record DraftRequest(WorldSnapshot World, DraftBinding Binding, DraftCapability Capability,
    DraftBinding? Approved, Guid Grant, long PayerRevision, DateTimeOffset Until, string? Batch = null,
    bool Background = false, bool PlaybackBusy = false, long? ApprovedDefaultGeneration = null);

internal sealed record DraftQuote(string Fingerprint, string TaskName, string Payer, long Micros,
    int Tokens, DateTimeOffset Expires, int Facts, string Approval = "");

internal sealed class DraftPreview(DraftQuote quote)
{
    private int _used;
    public DraftQuote Quote { get; } = quote;
    public bool Consume() => Interlocked.Exchange(ref _used, 1) == 0;
}

internal sealed record DraftDelivery(JsonElement Input, HostedAiClient.Prepared? Prepared)
{
    public override string ToString() => "Draft delivery";
}

/// <summary>Unregistered. M8A supplies synthetic transports and a temporary M6 store only.</summary>
internal sealed class DraftRun(AiRoutingRepository store, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, byte> _busy = new();
    private readonly ConcurrentDictionary<string, byte> _finished = new();

    public DraftPreview? Preview(DraftRequest request)
    {
        if (Prepare(request) is not { } job || _finished.ContainsKey(job.Quote.Fingerprint) ||
            job.Key is { } key && !store.CanPreviewDraft(key, Hold(job, request), request.PayerRevision))
        {
            return null;
        }
        return new(job.Quote);
    }

    private static CloudHold Hold(Work job, DraftRequest request) =>
        new(job.Quote.Fingerprint, job.Quote.TaskName, request.Binding.Model, HostedTariff.Revision,
            job.Quote.Tokens, job.Quote.Micros, request.Batch == null ? null :
                AiFeatureFingerprint.Compute(request.World.Scope.Library.ToString(), request.Batch), job.Full);

    private sealed record Work(DraftQuote Quote, DraftPacket Packet, CloudCredential? Key, bool Full, HostedAiClient.Prepared? Hosted);

    private Work? Prepare(DraftRequest request)
    {
        var binding = request.Binding;
        var scope = request.World.Scope;
        var now = clock.GetUtcNow();
        if (request.ApprovedDefaultGeneration is { } approvedGeneration)
        {
            var route = store.Current();
            if (route.Default != binding.Connection || route.Generation != approvedGeneration)
            {
                return null;
            }
        }
        if (request.Approved != binding || request.Grant == Guid.Empty || request.Until <= now ||
            !request.Capability.Current(binding, now) || request.Background && (!scope.Shared || request.PlaybackBusy) ||
            request.Batch != null && (!request.Background || !scope.Shared))
        {
            return null;
        }
        var packet = DraftContract.Project(request.World, binding.Destination, now, binding.Context - DraftContract.MaxOutput);
        if (packet == null)
        {
            return null;
        }

        var task = scope.Shared ? DraftFunding.LibraryTask : DraftFunding.PrivateTask;
        var owner = scope.Shared ? AiRoutingRepository.Shared : scope.Profile.ToString();
        var full = false;
        CloudCredential? key = null;
        HostedAiClient.Prepared? prepared = null;
        long micros = 0;
        var tokens = 0;
        if (binding.Destination == Destination.Hosted)
        {
            key = store.CloudKey(owner, binding.Connection);
            if (owner != binding.Owner || key == null || key.Generation != binding.Generation ||
                key.Provider != binding.Provider || key.VerifiedUntil <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
                !CloudInference.PriceCurrent(now) || store.PayerRevision(owner) != request.PayerRevision)
            {
                return null;
            }
            var tariff = HostedTariff.Get(key.Provider);
            if (tariff.Model != binding.Model)
            {
                return null;
            }
            prepared = HostedAiClient.Prepare(tariff, DraftContract.Instruction, packet.Input,
                DraftContract.Schema, DraftContract.MaxOutput);
            if (prepared.Tokens > Math.Min(binding.Context, DraftContract.MaxInput + DraftContract.MaxOutput))
            {
                return null;
            }
            full = store.FullContext(owner);
            tokens = full ? tariff.Context + DraftContract.MaxOutput : prepared.Tokens;
            micros = full ? tariff.Ceiling(DraftContract.MaxOutput) : prepared.Micros;
        }

        // The approval binds local identities and policy as well as the wire input. Only the digest enters the ledger.
        var fingerprint = AiFeatureFingerprint.Compute(JsonSerializer.Serialize(new
        {
            task,
            owner,
            scope,
            binding,
            request.Grant,
            request.Background,
            request.ApprovedDefaultGeneration,
            packet.Input,
            packet.Items,
            packet.Evidence,
            gaps = request.World.Gaps.Distinct().Order(),
            HostedTariff.Revision,
            full,
            micros
        }));
        var expires = now.AddMinutes(2) < request.Until ? now.AddMinutes(2) : request.Until;
        var approval = AiFeatureFingerprint.Compute(fingerprint, JsonSerializer.Serialize(new
        {
            request.PayerRevision,
            request.Batch,
            request.Until,
            request.Capability.Tested
        }));
        return new(new(fingerprint, task, owner, micros, tokens, expires, packet.Evidence.Count, approval), packet, key, full, prepared);
    }

    public async Task<DraftChanges?> ExecuteAsync(DraftPreview preview, Func<DraftRequest> current,
        Func<DraftDelivery, CancellationToken, Task<HostedReply>> simulate, CancellationToken ct)
    {
        var request = current();
        var job = Prepare(request);
        var id = preview.Quote.Fingerprint;
        var connection = request.Binding.Connection;
        bool Valid()
        {
            var next = current();
            return clock.GetUtcNow() < preview.Quote.Expires && request.PayerRevision == next.PayerRevision &&
                request.Batch == next.Batch && Prepare(next)?.Quote.Approval == preview.Quote.Approval;
        }
        if (job == null || job.Quote.Fingerprint != id || ct.IsCancellationRequested ||
            _finished.ContainsKey(id) || !Valid() || !preview.Consume() || !_busy.TryAdd(connection, 0))
        {
            return null;
        }

        var held = false;
        var sent = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            if (_finished.ContainsKey(id))
            {
                return null;
            }
            if (job.Key is { } key)
            {
                var scope = job.Packet.Scope;
                var grant = new DraftFunding(scope.Profile, scope.Library, scope.Shared, request.World.Administrator,
                    key.Account, key.Generation, request.PayerRevision, id, preview.Quote.Expires);
                held = await store.HoldDraftAsync(key, Hold(job, request), grant, deadline.Token);
                if (!held)
                {
                    return null;
                }
            }
            if (!Valid() || deadline.IsCancellationRequested)
            {
                return null;
            }

            sent = true;
            var delivery = simulate(new(job.Packet.Input, job.Hosted), deadline.Token);
            HostedReply reply;
            try
            {
                reply = await delivery.WaitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (held && ct.IsCancellationRequested)
            {
                // Cancellation can race an already received usage receipt. Only settle it, never show the draft.
                reply = await delivery.WaitAsync(TimeSpan.FromSeconds(1));
            }
            var changes = reply.Value is { } value ? DraftContract.Read(job.Packet, value) : null;
            var accept = changes != null && !deadline.IsCancellationRequested && Valid();
            if (job.Key is { } payer)
            {
                var charge = HostedTariff.Get(payer.Provider).Price(reply.Input, reply.Output);
                if (reply.Input <= 0 || reply.Output < 0 || reply.Output > DraftContract.MaxOutput ||
                    reply.Input + reply.Output > job.Quote.Tokens || charge > job.Quote.Micros)
                {
                    await store.RecordOverrunAsync(id, reply.Input + reply.Output, charge);
                    return null;
                }
                if (!await store.SettleAsync(id, reply.Input + reply.Output, charge, accept ? "Completed" : "Discarded"))
                {
                    return null;
                }
            }
            if (!accept || !Valid() || deadline.IsCancellationRequested)
            {
                return null;
            }
            _finished.TryAdd(id, 0);
            return changes;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or TimeoutException or InvalidOperationException)
        {
            // Delivery is uncertain after send. Preserve the reservation and never return provider error text.
            return null;
        }
        finally
        {
            _busy.TryRemove(connection, out _);
            if (held && !sent)
            {
                await store.ReleaseUnsentAsync(id);
            }
        }
    }
}
