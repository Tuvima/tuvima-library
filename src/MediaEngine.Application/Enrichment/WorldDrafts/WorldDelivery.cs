using System.Text.Json;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

// A qualification is for the precise route, installation and task. A choice-only evaluation
// cannot grant a schema 2 multi-row capability. Only the internal release issuer can attest this task.
internal sealed record WorldQualification(DraftBinding Binding, string Installation, string Protocol,
    DateTimeOffset Until, bool Passed);

internal sealed record WorldDeliveryState(StoryAccount Account, WorldFile File, WorldIdentities Ids,
    WorldExcerpt[] Sources, Assertion[] Reviewed, DraftCapability Capability, WorldQualification Qualification,
    string Installation, long PermissionRevision, bool Administrator, bool Enabled, bool MayEdit);

internal sealed class WorldDelivery
{
    internal static readonly string Protocol = WorldDraftPacket.Digest(new
    {
        WorldDraftPacket.Version,
        WorldDraftPacket.Instruction,
        WorldDraftPacket.Schema,
        layout = "scoped-endpoints-v1"
    });

    private readonly WorldDraftPacket _packet;
    private readonly DiscoveredLink[] _links;
    private readonly DateTimeOffset _expires;
    private int _used;
    internal WorldDraftPacket Packet => _packet;
    internal IReadOnlyList<DiscoveredLink> Links => _links;
    internal JsonElement Preview => _packet.Delivery.Input;
    internal DraftBinding Route => _packet.Binding;
    internal string Approval { get; } = Guid.NewGuid().ToString("N");

    private WorldDelivery(WorldDraftPacket packet, DiscoveredLink[] links, DateTimeOffset expires)
    {
        _packet = packet;
        _links = links;
        _expires = expires;
    }

    internal static JsonElement Input(GrantedConnection[] grants) =>
        JsonSerializer.SerializeToElement(new
        {
            version = WorldDraftPacket.Version,
            work = "work1",
            continuity = "continuity1",
            newEntries = false,
            sources = grants.Select((g, i) => new
            {
                evidence = $"s{i + 1}",
                statement = g.Statement,
                // Only names already present in the permitted excerpt may leave Library.
                from = g.Statement.Contains(g.Name, StringComparison.Ordinal) ? g.Name : null,
                to = g.Statement.Contains(g.Target, StringComparison.Ordinal) ? g.Target : null,
                subject = g.Subject,
                relation = g.Relation,
                target = g.Type,
                role = g.Role ?? "none"
            })
        });

    internal static WorldDelivery? Prepare(WorldDeliveryState state, DateTimeOffset now)
    {
        var route = state.Capability.Binding;
        var proof = state.Qualification;
        var file = state.File;
        if (!state.Enabled || !state.Administrator || !state.MayEdit || state.PermissionRevision < 1 ||
            state.Account != state.Ids.Account || route.Owner != state.Account.Owner.ToString() ||
            route.Destination != Destination.LocalServer || route.Adapter != "Unsloth" ||
            route.Connection != "Unsloth" && !Guid.TryParseExact(route.Connection, "D", out _) ||
            route.Provider != null || string.IsNullOrWhiteSpace(route.Model) || route.Generation <= 0 ||
            route.Context < 8192 || route.Version != WorldDraftPacket.Version || !state.Capability.Current(route, now) ||
            !proof.Passed || proof.Until <= now || proof.Binding != route || proof.Protocol != Protocol ||
            string.IsNullOrWhiteSpace(state.Installation) || state.Installation != proof.Installation)
        {
            return null;
        }

        var links = WorldDiscovery.Find(file, state.Ids, route.Destination, state.Sources, now)
            .Where(link => WorldEvidencePolicy.Allows(link.Grant))
            .Where(link => !state.Reviewed.Any(x => x.Account == state.Account && x.Reviewed &&
                (x.Edition == null || x.Edition == file.Edition) && x.Fact.Relation.ToString() == link.Grant.Relation &&
                (x.Fact.From == link.From && x.Fact.To == link.To ||
                 x.Fact.Relation == Relation.Sibling && x.Fact.To == link.From && x.Fact.From == link.To)))
            .ToArray();
        if (links.Length == 0)
        {
            return null;
        }
        var grants = links.Select(x => x.Grant).ToArray();
        var input = Input(grants);
        // Conservative UTF-8 bound. Leave room for the response and framing.
        int size = JsonSerializer.SerializeToUtf8Bytes(new
        {
            WorldDraftPacket.Instruction,
            input,
            WorldDraftPacket.Schema
        }).Length;
        if (size > DraftContract.MaxInput || size + DraftContract.MaxOutput + 512 > route.Context)
        {
            return null;
        }
        var fingerprint = WorldDraftPacket.Digest(new
        {
            state.Account,
            state.PermissionRevision,
            state.Ids.Revision,
            state.Capability,
            proof,
            file,
            links,
            input
        });
        var until = grants.Min(x => x.Expires);
        return new(new(route, grants, new(input, null), fingerprint, 0, until.ToUnixTimeSeconds()), links, now.AddMinutes(2));
    }

    // The caller gets review candidates only. No path here appends to the World or returns model prose.
    internal async Task<DiscoveredLink[]?> ReviewAsync(string approval, Func<WorldDeliveryState?> current,
        Func<DraftBinding, DraftDelivery, CancellationToken, Task<JsonElement>> simulate,
        TimeProvider clock, CancellationToken cancellation)
    {
        bool Valid() => !cancellation.IsCancellationRequested && clock.GetUtcNow() < _expires &&
            current() is { } state && Prepare(state, clock.GetUtcNow())?._packet.Fingerprint == _packet.Fingerprint;
        if (approval != Approval || Interlocked.Exchange(ref _used, 1) != 0 || !Valid())
        {
            return null;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var reply = await simulate(Route, _packet.Delivery, deadline.Token).WaitAsync(deadline.Token);
            if (deadline.IsCancellationRequested || !Valid() || reply.ValueKind != JsonValueKind.Object ||
                _packet.Read(reply, out var excluded) is not { } indices ||
                excluded != 0 || indices.Length != reply.GetProperty("rows").GetArrayLength())
            {
                return null;
            }
            return indices.Select(index => _links[index]).ToArray();
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or HttpRequestException or JsonException)
        {
            return null;
        }
    }
}
