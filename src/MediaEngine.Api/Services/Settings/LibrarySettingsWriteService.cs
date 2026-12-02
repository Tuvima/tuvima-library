using MediaEngine.Api.Services.Vault;
using MediaEngine.Application.Libraries;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.Settings;
using MediaEngine.Application.Vault;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.Configuration;
using LibrariesConfigurationSettingsDto = MediaEngine.Contracts.Settings.LibrariesConfigurationDto;
using UpdateLibrariesRequest = MediaEngine.Contracts.Settings.UpdateLibrariesRequest;

namespace MediaEngine.Api.Services.Settings;

/// <summary>
/// Saves the whole libraries configuration (Settings > Libraries): checks it, writes it with each folder's first check, stops jobs for
/// folders that are no longer managed, puts the import folder to work and makes sure each View-enabled profile has its personal space.
/// </summary>
internal sealed class LibrarySettingsWriteService(
    IConfigurationLoader configLoader,
    LibraryKindListService libraryKinds,
    ViewStorageService viewStorage,
    IProfileRepository profiles,
    IViewProfileRepository viewProfiles,
    ServerFolderBrowserService folders,
    IFileOrganizer organizer,
    ImportFolderApplier importFolder,
    FolderJobService folderJobs,
    IVaultLibraryRepository vaultLibraries,
    FolderFirstCheckService firstChecks)
{
    public async Task<SettingsOutcome<LibrariesConfigurationSettingsDto>> SaveAsync(UpdateLibrariesRequest request, CancellationToken ct)
    {
        await LibraryWriteGate.Gate.WaitAsync(ct);
        try
        {
            var config = SettingsContractMapper.ToStorage(request);
            libraryKinds.NormaliseLookupFields(config);
            var vaultIds = await vaultLibraries.GetIdsAsync(ct);
            VaultLibrarySettings.KeepVault(configLoader.LoadLibraries(), config, vaultIds);
            FolderJobService.KeepEngineOwnedConversionState(configLoader.LoadLibraries(), config);
            var viewError = LibraryConfigurationValidation.ValidateViewStorage(config)
                ?? LibraryConfigurationValidation.ValidateViewRootChange(configLoader.LoadLibraries(), config)
                ?? ImportFolderValidation.Validate(config)
                ?? libraryKinds.ValidateLibraries(VaultLibrarySettings.WithoutVault(config, vaultIds));
            if (viewError is not null)
            {
                return SettingsOutcome.BadRequest(viewError);
            }
            var pathError = LibraryConfigurationValidation.ValidateConfiguredPaths(config);
            if (pathError is not null)
            {
                return SettingsOutcome.BadRequest(pathError);
            }

            var validationErrors = JsonConfigValidator.Validate(config, "libraries.json", configLoader.LoadLibraryKinds().Kinds);
            if (validationErrors.Count > 0)
            {
                return SettingsOutcome.BadRequest(string.Join(" ", validationErrors));
            }

            var sourceError = LibraryConfigurationValidation.ValidateLibrarySources(config, folders, organizer);
            if (sourceError is not null)
            {
                return SettingsOutcome.BadRequest(sourceError);
            }

            // Vault-protected is never switched on or off here.
            var accessError = LibraryAccessChangeService.Validate(
                configLoader.LoadLibraries(), VaultLibrarySettings.WithoutVault(config, vaultIds), vaultIds);
            if (accessError is not null)
            {
                return SettingsOutcome.BadRequest(accessError);
            }

            await firstChecks.SaveLibrariesWithFirstChecksAsync(configLoader.SaveLibraries, configLoader.LoadLibraries(), config, vaultIds, ct);
            await folderJobs.StopJobsForUnmanagedFoldersAsync(config, ct);
            await importFolder.ApplyAsync(ct);
            foreach (var profile in await profiles.GetAllAsync(ct))
            {
                if ((await viewProfiles.GetPolicyAsync(profile.Id, ct)).ViewEnabled)
                {
                    await viewStorage.EnsurePersonalSpaceAsync(profile.Id, ct);
                }
            }

            return SettingsContractMapper.ToContract(VaultLibrarySettings.WithoutVault(config, vaultIds), configLoader);
        }
        finally { LibraryWriteGate.Gate.Release(); }
    }
}
