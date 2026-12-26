using System.Text.Json;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

// Keep a single selected passage bound to its server cursor through preview and review.
// Never resolve an asset path from the preview, or substitute a different grant after approval.
internal sealed class WorldSelectedDraft
{
    private readonly WorldDelivery _preview;
    private readonly WorldCursor _scope;
    private readonly WorldExcerpt _excerpt;

    internal IReadOnlyList<DiscoveredLink> Links => _preview.Links;
    internal WorldDraftPacket Bind(string preferenceVersion) => _preview.Packet with
    {
        Fingerprint = WorldDraftPacket.Digest(new
        {
            _preview.Packet.Fingerprint,
            preferenceVersion,
            _scope.Selection,
            _scope.Track,
            _scope.PositionMs,
            _scope.Aligned
        })
    };
    internal JsonElement Preview => _preview.Preview;
    internal string Approval => _preview.Approval;

    private WorldSelectedDraft(WorldDelivery preview, WorldCursor scope, WorldExcerpt excerpt)
    {
        _preview = preview;
        _scope = scope;
        _excerpt = excerpt;
    }

    private static bool Matches(WorldCursor scope, WorldDeliveryState state) =>
        state.Enabled && state.MayEdit && state.Administrator && scope.Permission == state.PermissionRevision &&
        state.File == scope.File && state.Account == scope.Selection.Grant.Account &&
        scope.Identities.Account == state.Account && scope.Identities.Revision == state.Ids.Revision &&
        scope.Selection.Grant.External && state.Qualification.Passed &&
        state.Qualification.Protocol == WorldDelivery.Protocol;

    internal static async Task<WorldSelectedDraft?> PrepareAsync(WorldCursor scope,
        Func<WorldCursor?> cursor, Func<WorldDeliveryState?> access, Func<CancellationToken, Task<Stream>> open,
        TimeProvider clock, CancellationToken ct)
    {
        WorldCursor? Current() => access() is { } state && Matches(scope, state) ? cursor() : null;
        var passage = await WorldSourceReader.ReadAsync(scope, Current, open, clock, ct);
        if (passage == null || access() is not { } latest || !Matches(scope, latest) || cursor() != scope)
        {
            return null;
        }
        var draft = WorldDelivery.Prepare(latest with { Sources = [passage.Excerpt] }, clock.GetUtcNow());
        return draft == null ? null : new(draft, scope, passage.Excerpt);
    }

    internal Task<DiscoveredLink[]?> ReviewAsync(string approval, Func<WorldCursor?> cursor,
        Func<WorldDeliveryState?> access, Func<DraftBinding, DraftDelivery, CancellationToken, Task<JsonElement>> simulate,
        TimeProvider clock, CancellationToken ct)
    {
        WorldDeliveryState? Current() => cursor() == _scope && access() is { } state && Matches(_scope, state)
            ? state with { Sources = [_excerpt] } : null;
        return _preview.ReviewAsync(approval, Current, simulate, clock, ct);
    }
}
