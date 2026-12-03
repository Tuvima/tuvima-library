using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Settings;
using MediaEngine.Contracts.Setup;
using MediaEngine.Contracts.System;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<SetupServerIdentityDto?> GetSetupServerIdentityAsync(string? setupSession, CancellationToken ct = default);
    Task<SetupServerIdentityDto?> SaveSetupServerIdentityAsync(SetupServerIdentityDto identity, string? setupSession, CancellationToken ct = default);
    Task<SetupLocaleDto?> GetSetupLocaleAsync(string? setupSession, CancellationToken ct = default);
    Task<SetupLocaleDto?> SaveSetupLocaleAsync(SetupLocaleDto locale, string? setupSession, CancellationToken ct = default);
    Task<SetupStatusDto?> GetSetupStatusAsync(CancellationToken ct = default);
    /// <summary>
    /// Starts setup. <paramref name="request"/> carries the Dashboard's own ingress classification and, when the
    /// visitor is not on this computer, the setup code they typed.
    /// </summary>
    Task<SetupBeginOutcome> BeginSetupAsync(SetupBeginRequest request, CancellationToken ct = default);
    Task<SetupPreflightDto?> RunSetupPreflightAsync(string? setupSession, CancellationToken ct = default);

    /// <summary>The tools list alone, so setup can follow a tool download without repeating the server check.</summary>
    Task<ToolRequirementsDto?> GetSetupToolRequirementsAsync(string? setupSession, CancellationToken ct = default);
    /// <summary>The Graphics hardware row on the Tools step: tests the graphics encoders once FFmpeg is ready and returns what was found.</summary>
    Task<GraphicsHardwareDto?> TestSetupGraphicsHardwareAsync(string? setupSession, CancellationToken ct = default);

    /// <summary>The "Checking your system" benchmark: measures how many videos this computer can prepare at once and keeps the answer as the default.</summary>
    Task<PlaybackCapacityDto?> RunSetupSystemCheckAsync(string? setupSession, CancellationToken ct = default);
    Task<SetupAdministratorOutcome> CreateSetupAdministratorAsync(SetupAdministratorRequest request, string setupSession, CancellationToken ct = default);
    Task<SetupMediaLocationsDto?> ValidateSetupMediaLocationsAsync(string? setupSession, CancellationToken ct = default);
    Task<LibrariesConfigurationDto?> GetSetupLibrariesAsync(string? setupSession, CancellationToken ct = default);

    /// <summary>GET /setup/v1/library-kinds — the list of library kinds, readable with a setup session.</summary>
    Task<IReadOnlyList<LibraryKindDto>?> GetSetupLibraryKindsAsync(string? setupSession, CancellationToken ct = default);
    Task<LibrariesConfigurationDto?> UpdateSetupLibrariesAsync(UpdateLibrariesRequest request, string? setupSession, CancellationToken ct = default);
    /// <summary>The server folder roots during setup, or null when the Engine could not be reached.</summary>
    Task<IReadOnlyList<ServerStorageLocationDto>?> GetSetupServerFolderRootsAsync(string? setupSession, CancellationToken ct = default);
    Task<BrowseServerFoldersResultDto?> BrowseSetupServerFoldersAsync(BrowseServerFoldersRequest request, string? setupSession, CancellationToken ct = default);
    Task<ServerFolderValidationResultDto?> ValidateSetupServerFolderAsync(ValidateServerFolderRequest request, string? setupSession, CancellationToken ct = default);
    Task<ProviderCredentialOperationResultDto?> TestSetupProviderCredentialsAsync(string name, ProviderCredentialWriteRequest request, string? setupSession, CancellationToken ct = default);
    Task<ProviderCredentialOperationResultDto?> SaveSetupProviderCredentialsAsync(string name, ProviderCredentialWriteRequest request, string? setupSession, CancellationToken ct = default);
    Task<SetupStatusDto?> DecideSetupStepAsync(string stepKey, string status, string? detail, string? setupSession, CancellationToken ct = default);
    Task<SetupBackupInspectionDto?> UploadSetupBackupAsync(Stream stream, string fileName, string setupSession, CancellationToken ct = default);
    Task<SetupRestoreConfirmationDto?> ConfirmSetupRestoreAsync(Guid operationId, string setupSession, string? keysPin = null, IReadOnlyList<RestoreFolderMoveDto>? folderMoves = null, CancellationToken ct = default);
    Task<SetupReadinessDto?> GetSetupReadinessAsync(string? setupSession, CancellationToken ct = default);
    Task<SetupStatusDto?> CompleteSetupAsync(string? setupSession, CancellationToken ct = default);
}

/// <summary>What the Engine said to a request to start setup.</summary>
/// <param name="Started">The new setup session, or null when setup did not start.</param>
/// <param name="Refusal">Why the Engine refused (code needed, code wrong, or not on the home network), when it did.</param>
/// <summary>The created administrator, or why not: <see cref="Code"/> is the Engine's problem code (for example <c>not_available_here</c>) when it gave one.</summary>
public sealed record SetupAdministratorOutcome(SetupAdministratorResponse? Created, string? Code);

public sealed record SetupBeginOutcome(SetupStartResponse? Started, SetupBeginRefusalDto? Refusal);
