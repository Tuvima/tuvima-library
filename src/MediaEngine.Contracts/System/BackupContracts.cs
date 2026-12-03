using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.System;

public sealed record BackupArchiveDto(
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("size_bytes")] long SizeBytes,
    [property: JsonPropertyName("includes_secrets")] bool IncludesSecrets = false,
    [property: JsonPropertyName("includes_keys")] bool IncludesKeys = false);

/// <param name="KeysPin">Four digits. When set, provider and plugin keys travel inside the backup, sealed under this PIN; omit to leave keys out.</param>
public sealed record CreateBackupRequest(
    [property: JsonPropertyName("keys_pin")] string? KeysPin = null);

/// <param name="FolderMoves">Where each missing library folder is now (spec D25); omit when every folder is found or none is being re-pointed.</param>
public sealed record ScheduleRestoreRequest(
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("keys_pin")] string? KeysPin = null,
    [property: JsonPropertyName("folder_moves")] IReadOnlyList<RestoreFolderMoveDto>? FolderMoves = null);

/// <summary>Setup-time restore confirmation; the PIN is only needed when the backup holds keys.</summary>
/// <param name="FolderMoves">Where each missing library folder is now (spec D25); omit when every folder is found or none is being re-pointed.</param>
public sealed record ConfirmSetupRestoreRequest(
    [property: JsonPropertyName("keys_pin")] string? KeysPin = null,
    [property: JsonPropertyName("folder_moves")] IReadOnlyList<RestoreFolderMoveDto>? FolderMoves = null);

/// <summary>A library folder of a backup that this computer cannot find: "This folder was D:\Movies. Where is it now?" Names a path and a library, never a title.</summary>
/// <param name="Path">The folder as the backup holds it.</param>
/// <param name="LibraryName">The library the folder belongs to, for the question's context; null when it has none.</param>
public sealed record RestoreFolderDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("library_name")] string? LibraryName = null);

/// <summary>The answer to one folder question: the folder as the backup holds it, and where it is now. Every library folder at or under the old path moves with it.</summary>
public sealed record RestoreFolderMoveDto(
    [property: JsonPropertyName("old_path")] string OldPath,
    [property: JsonPropertyName("new_path")] string NewPath);

public sealed record RestoreValidationResultDto(
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("validated_at")] DateTimeOffset ValidatedAt,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("contents")] BackupContentsDto? Contents = null);

public sealed record ScheduleRestoreResultDto(
    [property: JsonPropertyName("scheduled")] bool Scheduled,
    [property: JsonPropertyName("restart_required")] bool RestartRequired,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("keys_status")] string? KeysStatus = null,
    [property: JsonPropertyName("restored_keys")] IReadOnlyList<string>? RestoredKeys = null,
    [property: JsonPropertyName("folders_to_scan")] int FoldersToScan = 0,
    [property: JsonPropertyName("folders_offline")] int FoldersOffline = 0,
    [property: JsonPropertyName("folders_repointed")] int FoldersRepointed = 0);

/// <summary>What a backup file holds, in counts read from its manifest. It names no title and no profile.</summary>
/// <param name="Profiles">Profiles in the backup.</param>
/// <param name="ConfigurationRows">Settings rows in the backup.</param>
/// <param name="PersonalItems">Rows of progress, bookmarks, favourites, choices and corrections.</param>
/// <param name="Titles">Titles the personal state is about.</param>
/// <param name="FileOnlyTitles">Titles that a restore can match by exact file only.</param>
public sealed record BackupContentsDto(
    [property: JsonPropertyName("profiles")] int Profiles,
    [property: JsonPropertyName("configuration_rows")] int ConfigurationRows,
    [property: JsonPropertyName("personal_items")] int PersonalItems,
    [property: JsonPropertyName("titles")] int Titles,
    [property: JsonPropertyName("file_only_titles")] int FileOnlyTitles,
    [property: JsonPropertyName("includes_keys")] bool IncludesKeys = false);

/// <summary>The latest restore, in counts. Never names a title.</summary>
public sealed record LatestRestoreDto(
    [property: JsonPropertyName("restored_at")] DateTimeOffset RestoredAt,
    [property: JsonPropertyName("backup_file_name")] string BackupFileName,
    [property: JsonPropertyName("applied")] int Applied,
    [property: JsonPropertyName("attached")] int Attached,
    [property: JsonPropertyName("yielded")] int Yielded,
    [property: JsonPropertyName("purged")] int Purged,
    [property: JsonPropertyName("rebuilding_from_folders")] bool RebuildingFromFolders = false,
    [property: JsonPropertyName("folders_scanning")] int FoldersScanning = 0,
    [property: JsonPropertyName("folders_offline")] int FoldersOffline = 0,
    [property: JsonPropertyName("fixes_applied")] int FixesApplied = 0,
    [property: JsonPropertyName("fixes_to_review")] int FixesSentToReview = 0,
    [property: JsonPropertyName("fixes_waiting")] int FixesWaiting = 0,
    [property: JsonPropertyName("fixes_being_applied")] int FixesBeingApplied = 0,
    [property: JsonPropertyName("fixes_kept_current")] int FixesKeptCurrent = 0);

/// <summary>What the Backup screen needs to know beyond the list of backups: counts only, never a title.</summary>
public sealed record BackupStateDto(
    [property: JsonPropertyName("file_only_titles")] int FileOnlyTitles,
    [property: JsonPropertyName("waiting_period_days")] int WaitingPeriodDays,
    [property: JsonPropertyName("still_waiting")] int StillWaiting,
    [property: JsonPropertyName("latest_restore")] LatestRestoreDto? LatestRestore,
    [property: JsonPropertyName("kept_fixes")] int KeptFixes = 0);

public sealed record UpdateWaitingPeriodRequest(
    [property: JsonPropertyName("days")] int Days);
