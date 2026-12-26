using MediaEngine.AI.Connections;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

// Server-owned ports. No registration, configuration shortcut or fixture fallback.
// Providers must re-read the selection and permission revision on each observation.
internal abstract class WorldDraftRuntime : IWorldDraftAccess
{
    internal virtual bool Enabled => false;
    internal abstract DraftCapability? Capability(Guid owner, Guid library);
    internal abstract WorldCursor? Cursor(StoryAccount account, WorldFile file);
    internal abstract WorldDeliveryState? Authority(StoryAccount account, WorldFile file);
    internal abstract Task<Stream> OpenAsync(WorldCursor cursor, CancellationToken ct);
    internal abstract Task<HostedReply> SendAsync(DraftBinding binding, Guid attempt, DraftDelivery delivery, CancellationToken ct);

    public DraftAccess? Access(Guid owner, Guid library)
    {
        if (!Enabled || Capability(owner, library) is not { } capability)
        {
            return null;
        }
        var b = capability.Binding;
        return b.Owner == owner.ToString() && b.Destination == Destination.LocalServer &&
            b.Connection == "Unsloth" && b.Adapter == b.Connection && b.Provider == null
            ? new(b.Connection, b.Generation, 0, [capability]) : null;
    }

    internal async Task<WorldSelectedDraft?> PrepareAsync(StoryAccount account, WorldFile file, DraftCapability capability,
        TimeProvider clock, CancellationToken ct)
    {
        WorldCursor? Current() => Enabled ? Cursor(account, file) : null;
        WorldDeliveryState? Check() => Enabled && Capability(account.Owner, account.Library) == capability &&
            Authority(account, file) is { } state && state.Account == account && state.File == file &&
            state.Capability == capability ? state : null;

        if (Current() is not { CanRead: true } scope || scope.File != file || scope.Identities.Account != account)
        {
            return null;
        }
        return await WorldSelectedDraft.PrepareAsync(scope, Current, Check,
            token => OpenAsync(scope, token), clock, ct);
    }
}
