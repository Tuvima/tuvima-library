using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.View;

/// <summary>
/// The disk space behind the libraries a caller may open, for the capacity line in View and the other areas. The caller is checked first,
/// then the area's feature, then each library, and the Vault's folders are left out while the Vault is locked (Videos spec D17, D45).
/// </summary>
internal sealed class ViewLibraryCapacityService(
    IConfigurationLoader configuration,
    IViewRequestProfileContext identity,
    IAccountAccessDecisionService accounts,
    IVaultLibraryRepository vaultLibraries)
{
    /// <param name="area">The area asked for (view, collections, read, watch, listen); empty means view.</param>
    /// <param name="isVaultUnlocked">Whether this request's person has Vault mode on, asked only when the Vault has libraries.</param>
    public async Task<ViewOutcome<LibraryCapacityDto>> GetAsync(string? area, Func<CancellationToken, ValueTask<bool>> isVaultUnlocked, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (!authority.IsAuthenticated)
        {
            return ViewOutcome.Unauthenticated();
        }
        var normalizedArea = string.IsNullOrWhiteSpace(area) ? "view" : area.Trim().ToLowerInvariant();
        var config = configuration.LoadLibraries();
        var candidates = new List<(string Label, string Path)>();
        if (normalizedArea == "view")
        {
            if (!(await accounts.EvaluateFeatureAsync(authority, AccountFeatureId.View, ct)).IsAllowed)
            {
                return ViewOutcome.Forbid();
            }
            var location = config.StorageLocations.FirstOrDefault(value =>
                string.Equals(value.Id, config.ViewStorage.StorageLocationId, StringComparison.OrdinalIgnoreCase));
            if (location is not null)
            {
                candidates.Add(("View", Path.Combine(location.Path, config.ViewStorage.RelativeRoot)));
            }
        }
        else
        {
            var libraries = normalizedArea == "collections"
                ? config.Libraries
                : config.Libraries.Where(library => string.Equals(library.Area, normalizedArea, StringComparison.OrdinalIgnoreCase));
            // The Vault's folders and the disk they sit on are not part of the shared capacity picture; they show only inside
            // Vault mode (Videos spec D17, D45).
            var vaultIds = await vaultLibraries.GetIdsAsync(ct);
            var hideVault = vaultIds.Count > 0 && !await isVaultUnlocked(ct);
            foreach (var library in libraries)
            {
                if (hideVault && vaultIds.Contains(library.Id))
                {
                    continue;
                }

                var feature = library.Area.ToLowerInvariant() switch { "read" => AccountFeatureId.Read, "watch" => AccountFeatureId.Watch, "listen" => AccountFeatureId.Listen, _ => AccountFeatureId.View };
                if (!Guid.TryParse(library.Id, out var libraryId)
                    || !(await accounts.EvaluateFeatureAsync(authority, feature, ct)).IsAllowed
                    || !(await accounts.EvaluateLibraryAsync(authority, libraryId, ct)).IsAllowed)
                {
                    continue;
                }
                candidates.AddRange(library.Sources.Where(source => !string.IsNullOrWhiteSpace(source.Path)).Select(source => (library.Name, source.Path)));
            }
        }

        var locations = candidates.GroupBy(candidate => CapacityRoot(candidate.Path), StringComparer.OrdinalIgnoreCase)
            .Where(grouping => !string.IsNullOrWhiteSpace(grouping.Key))
            .Select(grouping => Capacity(grouping.Select(value => value.Label).Distinct().ToArray(), grouping.Key!))
            .ToList();
        return new LibraryCapacityDto(normalizedArea, locations, DateTimeOffset.UtcNow);
    }

    private static string? CapacityRoot(string path)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(path)); }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static LibraryCapacityLocationDto Capacity(IReadOnlyList<string> labels, string root)
    {
        var label = string.Join(" + ", labels);
        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady
                ? new(label, drive.TotalSize, drive.AvailableFreeSpace, true)
                : new(label, null, null, false);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return new(label, null, null, false);
        }
    }
}
