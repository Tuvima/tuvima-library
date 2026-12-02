using MediaEngine.Api.Services.Unmatched;
using MediaEngine.Api.Services.Vault;
using MediaEngine.Application.Libraries;
using MediaEngine.Application.Services;
using MediaEngine.Application.Unmatched;
using MediaEngine.Application.Vault;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;
using LibrariesConfigurationSettingsDto = MediaEngine.Contracts.Settings.LibrariesConfigurationDto;

namespace MediaEngine.Api.Services.Settings;

/// <summary>The saved libraries as the Settings screen reads them: no Vault libraries, and each library's counts only for a caller whose scope covers it.</summary>
internal sealed class LibrarySettingsReadService(
    IConfigurationLoader configLoader,
    IVaultLibraryRepository vaultLibraries,
    UnmatchedCountService unmatchedCounts,
    FolderFirstCheckService firstChecks,
    IReviewQueueReadService reviewQueue)
{
    /// <summary>
    /// <paramref name="authority"/> is asked only after the libraries are read, in the same place the route used to ask it, so a caller is
    /// never looked up before there is something to show.
    /// </summary>
    public async Task<LibrariesConfigurationSettingsDto> GetAsync(Func<ValueTask<RequestAuthority>> authority, CancellationToken ct)
    {
        // Vault libraries are in no Libraries list (Videos spec D45).
        var result = SettingsContractMapper.ToContract(
            VaultLibrarySettings.WithoutVault(configLoader.LoadLibraries(), await vaultLibraries.GetIdsAsync(ct)), configLoader);

        // Each library's Unmatched count (kept-as-is files excluded) is read only for a caller whose scope covers the library; anyone
        // else gets none (Library setup spec D34, security rule: scope before counts).
        var scope = UnmatchedScope.For(await authority());
        var counts = await unmatchedCounts.CountsAsync(scope, ct);
        foreach (var library in result.Libraries)
        {
            library.UnmatchedCount = counts.GetValueOrDefault(library.Id);
        }

        // Needs Review items per library (a different list from Unmatched), read for the same administrator scope only.
        if (scope.AllLibraries)
        {
            var reviews = await reviewQueue.GetPendingCountsByLibraryAsync(ct);
            foreach (var library in result.Libraries)
            {
                library.ReviewCount = reviews.GetValueOrDefault(library.Id);
            }
        }

        // A folder's first check (Library setup spec D35) is shown to an administrator only, like the Unmatched count above.
        if (scope.AllLibraries)
        {
            var running = (await firstChecks.ListAsync(ct)).ToDictionary(item => item.Check.SourceId, StringComparer.OrdinalIgnoreCase);
            foreach (var source in result.Libraries.SelectMany(library => library.Sources))
            {
                source.FirstCheck = FolderFirstCheckService.ToSourceDto(
                    running.GetValueOrDefault(source.Id));
            }
        }

        return result;
    }
}
