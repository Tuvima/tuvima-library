using System.Collections.Concurrent;
using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal enum WorldPurpose { Draft, Question }

// These attestations come only from the trusted release/guide owner, never a request,
// model enumeration, general service verification, a plugin or the Choice benchmark.
internal sealed record WorldRoutePermit(WorldPurpose Purpose, Guid Profile, Guid Library, Guid Service,
    string Label, string Installation, string Protocol, string ServiceRevision, long Revision, int Context,
    DateTimeOffset Tested, DateTimeOffset Until)
{
    internal WorldTrial? Trial { get; init; }
    internal Guid Lease { get; init; }
    internal Func<bool>? Check { get; init; }
    internal CancellationTokenRegistration Registration { get; set; }
}

internal sealed partial class WorldRuntimeHost(IDatabaseConnection database, AiRoutingRepository routing,
    LmStudioClient client, ISecretStore secrets, TimeProvider clock)
{
    private IDatabaseConnection Database => database;
    private AiRoutingRepository Routing => routing;
    private TimeProvider Clock => clock;
    private readonly ConcurrentDictionary<(WorldPurpose, Guid, Guid, Guid), WorldRoutePermit> _routes = new();
    private readonly SemaphoreSlim _dispatch = new(1, 1);
    private readonly ConcurrentDictionary<(Guid, Guid, WorldPurpose), int> _usage = new();
    internal static readonly string QuestionProtocol = WorldDraftPacket.Digest(new
    {
        CompanionTurn.Instruction,
        CompanionTurn.Schema,
        layout = "reviewed-references-v1"
    });

    internal static string Fingerprint(VerifiedModel service) => WorldDraftPacket.Digest(new
    {
        service.Id,
        service.Model,
        service.Origin,
        service.Direct,
        service.ProtectedKey
    });

    private VerifiedModel? Resolve(WorldRoutePermit permit)
    {
        if (permit.Lease != Guid.Empty && permit.Check != null)
        {
            try
            {
                if (permit.Check() && Verify(permit) is { } service)
                {
                    return service;
                }
            }
            catch (Exception)
            {
                // An unavailable installation cannot establish current authority.
            }
        }
        Retire(permit);
        return null;
    }

    private VerifiedModel? Verify(WorldRoutePermit permit)
    {
        var now = clock.GetUtcNow();
        if (!Enum.IsDefined(permit.Purpose) || permit.Profile == Guid.Empty || permit.Library == Guid.Empty ||
            permit.Service == Guid.Empty || permit.Revision < 1 || permit.Context < 8192 ||
            string.IsNullOrWhiteSpace(permit.Installation) || string.IsNullOrWhiteSpace(permit.Label) ||
            permit.Tested > now || permit.Until <= now || permit.Until > permit.Tested.AddHours(24) ||
            permit.Protocol != (permit.Purpose == WorldPurpose.Draft ? WorldDelivery.Protocol : QuestionProtocol) ||
            routing.Current().Revision != permit.Revision ||
            routing.Verified(permit.Service.ToString()) is not { Direct: true } service ||
            Fingerprint(service) != permit.ServiceRevision ||
            !Uri.TryCreate(service.Origin, UriKind.Absolute, out var uri) || !uri.IsLoopback ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }
        return service;
    }

    private bool Install(WorldRoutePermit permit)
    {
        if (Resolve(permit) == null)
        {
            return false;
        }
        return _routes.TryAdd((permit.Purpose, permit.Profile, permit.Library, permit.Service), permit);
    }

    internal void Revoke(Guid service)
    {
        foreach (var permit in _routes.Values.Where(p => p.Service == service))
        {
            Retire(permit);
        }
    }

    internal bool Active(WorldPurpose purpose) =>
        _routes.Values.Any(p => p.Purpose == purpose && Current(p));

    private bool Current(WorldRoutePermit permit) =>
        _routes.TryGetValue((permit.Purpose, permit.Profile, permit.Library, permit.Service), out var live) &&
        ReferenceEquals(live, permit) && Resolve(permit) != null;

    internal int Usage(Guid profile, Guid library, WorldPurpose purpose) =>
        _usage.GetValueOrDefault((profile, library, purpose));

    private async Task<JsonElement> DispatchAsync(WorldRoutePermit permit, object input,
        Func<CancellationToken, Task<bool>> recheck, CancellationToken ct)
    {
        if (!await _dispatch.WaitAsync(0, ct))
        {
            throw new LocalGenerationNotSentException();
        }
        try
        {
            if (permit.Trial is not { Available: true } trial || !Current(permit) ||
                Resolve(permit) is not { } service || !await recheck(ct))
            {
                throw new LocalGenerationNotSentException();
            }
            var key = service.ProtectedKey == null ? null : secrets.Decrypt(service.ProtectedKey);
            if (service.ProtectedKey != null && string.IsNullOrWhiteSpace(key))
            {
                throw new LocalGenerationNotSentException();
            }
            bool draft = permit.Purpose == WorldPurpose.Draft;
            var schema = draft ? WorldDraftPacket.Schema : CompanionTurn.Schema;
            var instruction = draft ? WorldDraftPacket.Instruction : CompanionTurn.Instruction;
            var limit = draft ? 2048 : 512;
            if (JsonSerializer.SerializeToUtf8Bytes(new { input, schema, instruction }).Length + limit + 512 > permit.Context)
            {
                throw new LocalGenerationNotSentException();
            }
            async Task<bool> Admit()
            {
                if (!await recheck(ct) || !Current(permit) || ct.IsCancellationRequested || !trial.Reserve())
                {
                    return false;
                }
                _usage.AddOrUpdate((permit.Profile, permit.Library, permit.Purpose), 1, (_, total) => checked(total + 1));
                return true;
            }

            var reply = await client.GenerateAsync(service.Origin, key, service.Model, service.Direct,
                instruction, input, schema, Admit, ct, limit);
            if (!Current(permit) || !await recheck(ct))
            {
                throw new InvalidOperationException();
            }
            return reply;
        }
        finally
        {
            _dispatch.Release();
        }
    }
}
