using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>
/// Where a source's playlist and guide locations are kept. A provider's address often holds a password (spec live-tv-and-dvr D11), so it is stored
/// encrypted in the same keys store plugin keys use, never in the data store, and is never logged or returned. One owner holds every source's
/// locations, named by source.
/// </summary>
internal sealed class LiveTvSourceSecrets(IConfigSecretsStore store)
{
    internal static readonly SecretOwner Owner = SecretOwner.Plugin("live-tv-sources");

    internal static string PlaylistName(Guid sourceId) => $"{sourceId:N}.playlist";

    internal static string GuideName(Guid sourceId) => $"{sourceId:N}.guide";

    public Task SetPlaylistAsync(Guid sourceId, string location, CancellationToken ct) =>
        store.SetAsync(Owner, new Dictionary<string, string> { [PlaylistName(sourceId)] = location.Trim() }, ct);

    public Task SetGuideAsync(Guid sourceId, string location, CancellationToken ct) =>
        store.SetAsync(Owner, new Dictionary<string, string> { [GuideName(sourceId)] = location.Trim() }, ct);

    public Task RemoveGuideAsync(Guid sourceId, CancellationToken ct) => store.RemoveAsync(Owner, GuideName(sourceId), ct);

    public async Task<string?> GetPlaylistAsync(Guid sourceId, CancellationToken ct) => await ReadAsync(PlaylistName(sourceId), ct).ConfigureAwait(false);

    public async Task<string?> GetGuideAsync(Guid sourceId, CancellationToken ct) => await ReadAsync(GuideName(sourceId), ct).ConfigureAwait(false);

    public async Task RemoveAllAsync(Guid sourceId, CancellationToken ct)
    {
        await store.RemoveAsync(Owner, PlaylistName(sourceId), ct).ConfigureAwait(false);
        await store.RemoveAsync(Owner, GuideName(sourceId), ct).ConfigureAwait(false);
    }

    private async Task<string?> ReadAsync(string name, CancellationToken ct)
    {
        try
        {
            return await store.GetAsync(Owner, name, ct).ConfigureAwait(false);
        }
        catch (SecretsUnreadableException)
        {
            throw new LiveTvSourceException("The saved address cannot be read on this computer. Enter it again on the source.");
        }
    }
}
