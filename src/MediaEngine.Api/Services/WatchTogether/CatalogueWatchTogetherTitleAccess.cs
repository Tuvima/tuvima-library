using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Domain.Authorization;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Security;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>
/// "May this person watch this file" for Watch Together: the catalogue's own asset rule (area, hidden libraries, a Kid's level, the Vault staying
/// hidden), so a session can never show a person something their profile could not open itself. Only films and episodes take part
/// (music and audiobook sessions come later), and the Vault never does: nothing in a room may depend on someone's Vault mode session.
/// </summary>
internal sealed class CatalogueWatchTogetherTitleAccess(
    CatalogueResourceAuthorizationService catalogue,
    IDatabaseConnection database) : IWatchTogetherTitleAccess
{
    public async ValueTask<bool> CanWatchAsync(RequestAuthority authority, Guid assetId, CancellationToken ct = default)
    {
        if (assetId == Guid.Empty)
        {
            return false;
        }

        string? mediaType;
        using (var connection = database.CreateConnection())
        {
            mediaType = CatalogueResourceReadRepository.QueryAssetResource(connection, assetId, ct)?.MediaType;
        }

        if (mediaType is null
            || !DisplayMediaRules.IsWatchKind(mediaType)
            || await catalogue.IsVaultItemAsync(assetId, ct).ConfigureAwait(false))
        {
            return false;
        }

        return await catalogue.EvaluateAssetAsync(authority, assetId, ApplicationPermissionIds.PlaybackRead, ct).ConfigureAwait(false)
            == CatalogueResourceAccess.Allowed;
    }
}
