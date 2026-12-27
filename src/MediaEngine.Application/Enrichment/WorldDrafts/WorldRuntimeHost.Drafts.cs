using System.Collections.Concurrent;
using MediaEngine.AI.Connections;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class WorldRuntimeHost
{
    private sealed record Passage(Guid Id, WorldRoutePermit Permit, WorldCursor Cursor, string Version, Assertion[] Reviewed,
        Func<CancellationToken, Task<Stream>> Open, Func<bool> Authorized);
    private readonly ConcurrentDictionary<(Guid, Guid), Passage> _passages = new();

    internal WorldDraftRuntime Drafts() => new DraftSession(this);

    // Only the source owner supplies bytes and the live permission/progress check.
    private bool SelectPassage(WorldRoutePermit permit, WorldSelection selection, long permission,
        Func<CancellationToken, Task<Stream>> open, Func<bool> authorized, string? track = null, long? positionMs = null)
    {
        var grant = selection.Grant;
        var scope = grant.Account;
        ClearPassage(scope.Owner, grant.Asset);
        if (permit.Purpose != WorldPurpose.Draft || !Current(permit) || scope.Owner != permit.Profile ||
            scope.Library != permit.Library || grant.Expires <= Clock.GetUtcNow() || permission < 1 || !authorized())
        {
            return false;
        }
        using var store = new PrivateWorldStore(Database);
        store.Observe();
        var file = store.Candidates(grant.Asset, scope.Owner).SingleOrDefault(x => x.Asset == grant.Asset);
        if (file == null || file.Edition != grant.Edition || file.Hash != grant.Hash ||
            scope != new StoryAccount(scope.Owner, Guid.Parse(file.Library), file.Work, file.Work))
        {
            return false;
        }
        var rows = store.Read(file, scope.Owner);
        var view = PrivateWorldService.Prepare(scope, file, rows, null, Clock.GetUtcNow(), out _);
        if (!store.Unchanged || view.Guide == null || view.Links.Length == 0)
        {
            return false;
        }
        var ids = new WorldIdentities(scope, view.Links.DistinctBy(x => x.From)
            .Select(x => new GuideEntry(x.From, scope, PrivateWorldService.Types[x.Type], x.Name)),
            revision: rows.LastOrDefault()?.Revision ?? 0);
        if (!WorldDiscovery.Allowed(file, ids, grant, Destination.LocalServer, Clock.GetUtcNow()) ||
            grant.Text != "" || grant.Reveal == null || !Current(permit) || !authorized())
        {
            return false;
        }
        var reviewed = view.Links.Where(x => x.Forward).Select(x => new Assertion(scope,
            new(x.From, Enum.Parse<Relation>(x.Relation), x.To, x.Role), [], true, file.Edition, x.Reveal, x.Reveal == null)).ToArray();
        _passages[(scope.Owner, grant.Asset)] = new(Guid.NewGuid(), permit, new(file, ids, selection, permission, true, track, positionMs, true),
            view.Version, reviewed, open, authorized);
        return true;
    }

    internal void ClearPassage(Guid owner, Guid asset) => _passages.TryRemove((owner, asset), out _);

    private sealed class DraftSession(WorldRuntimeHost host) : WorldDraftRuntime
    {
        private readonly Dictionary<DraftCapability, WorldRoutePermit> _choices = new();
        private DraftCapability? _choice;
        private Passage? _source;
        internal override bool CanPreview(DraftCapability route) =>
            _choices.TryGetValue(route, out var permit) && permit.Trial?.Available == true && host.Current(permit);
        internal override bool Enabled => host.Active(WorldPurpose.Draft);
        internal override int? Attempts(Guid owner, Guid library) => host.Usage(owner, library, WorldPurpose.Draft);
        public override DraftAccess? Access(Guid owner, Guid library)
        {
            var config = host.Routing.Current();
            _choices.Clear();
            foreach (var p in host._routes.Values.Where(p => p.Purpose == WorldPurpose.Draft &&
                p.Profile == owner && p.Library == library && p.Revision == config.Revision).OrderBy(p => p.Service))
            {
                if (host.Resolve(p) is { } service)
                {
                    _choices[new(new(Destination.LocalServer, p.Service.ToString(), service.Model, "Unsloth",
                        p.Revision, p.Context, Owner: owner.ToString(), Version: 2), p.Tested, null)] = p;
                }
            }
            return _choices.Count == 0 ? null : new(config.Default, config.Revision, 0, _choices.Keys.ToArray());
        }

        internal override string Label(DraftBinding binding) => _choices.Single(x => x.Key.Binding == binding).Value.Label;
        internal override void SelectRoute(DraftCapability capability) => _choice = capability;
        internal override DraftCapability? Capability(Guid owner, Guid library) =>
            _choice != null && _choices.TryGetValue(_choice, out var p) && p.Profile == owner &&
            p.Library == library && host.Current(p) ? _choice : null;

        internal override WorldCursor? Cursor(StoryAccount account, WorldFile file)
        {
            if (Capability(account.Owner, account.Library) is not { } choice ||
                !host._passages.TryGetValue((account.Owner, file.Asset), out var source) ||
                !ReferenceEquals(source.Permit, _choices[choice]) || source.Cursor.File != file ||
                source.Cursor.Identities.Account != account || source.Cursor.Selection.Grant.Expires <= host.Clock.GetUtcNow() ||
                !source.Authorized() || !ReferenceEquals(_source ??= source, source))
            {
                return null;
            }
            using var store = new PrivateWorldStore(host.Database);
            store.Observe();
            return store.Candidates(file.Asset, account.Owner).Any(x => x == file) &&
                PrivateWorldService.Prepare(account, file, store.Read(file, account.Owner), null, host.Clock.GetUtcNow(), out _)
                    .Version == source.Version && store.Unchanged ? source.Cursor : null;
        }

        internal override WorldDeliveryState? Authority(StoryAccount account, WorldFile file)
        {
            if (Cursor(account, file) is not { } cursor || _source == null || _choice == null)
            {
                return null;
            }
            var p = _source.Permit;
            // A renewed source or release cannot revive the previous confirmation.
            var instance = WorldDraftPacket.Digest(new { p.Installation, p.Lease, _source.Id });
            return new(account, file, cursor.Identities, [], _source.Reviewed, _choice,
                new(_choice.Binding, instance, p.Protocol, p.Until, true), instance, cursor.Permission, true, true, true);
        }

        internal override bool Ready(DraftBinding binding) => _choice?.Binding == binding && _source != null &&
            Cursor(_source.Cursor.Identities.Account, _source.Cursor.File) != null;
        internal override Task<Stream> OpenAsync(WorldCursor cursor, CancellationToken ct) =>
            _source?.Cursor == cursor && Ready(_choice!.Binding) ? _source.Open(ct) : throw new InvalidOperationException();
        internal override Task<HostedReply> SendAsync(DraftBinding binding, Guid attempt, DraftDelivery delivery, CancellationToken ct) =>
            throw new InvalidOperationException();
        internal override async Task<HostedReply> SendCheckedAsync(DraftBinding binding, Guid attempt, DraftDelivery delivery,
            Func<CancellationToken, Task<bool>> recheck, CancellationToken ct) =>
            new(await host.DispatchAsync(_source!.Permit, delivery.Input,
                async token => Ready(binding) && await recheck(token), ct), 0, 0);
    }
}
