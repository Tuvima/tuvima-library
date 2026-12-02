using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.View;

/// <summary>Maps what the View services read into the wire types the View actions answer with (moved unchanged from the connection point).</summary>
internal static class ViewContractMapper
{
    internal static ViewScopeResolutionDto ToContract(ViewScopeResolution value) =>
        new(
            value.Scope.IsOtherHousehold && value.Scope.Kind == ViewScopeKind.Shared
                ? new ViewResolvedScopeDto(ViewScopeKind.OtherShared, value.Scope.OtherViaProfileId, false)
                : new ViewResolvedScopeDto(
                    value.Scope.Kind,
                    value.Scope.ProfileId,
                    value.Scope.WasFallback),
            value.AvailableScopes
                .Select(option => new ViewScopeOptionDto(
                    option.Kind,
                    option.ProfileId,
                    option.Label,
                    option.AvatarColor,
                    option.AvatarUrl))
                .ToList());

    internal static ViewPreferencesDto ToContract(ViewProfilePreferences value) =>
        new(
            value.ProfileId,
            value.LastScopeKind,
            value.LastScopeProfileId,
            value.TimelineDensity,
            value.ViewerInfoOpen,
            value.UpdatedAt,
            value.DocumentsSort);

    /// <summary>
    /// A Gallery's cover is an item id. A profile is never handed the id of an item whose View kind it may not use
    /// (the Dashboard would fall back to the Gallery's first visible item).
    /// </summary>
    internal static ViewGalleryDto ToContract(ViewGallery value, IReadOnlyCollection<string> blockedKinds, ILocalAssetRepository assets) =>
        new(value.Id, value.OwnerProfileId, value.PersonalSpaceId, value.Name,
            value.Description, value.Kind, value.SmartRuleJson,
            value.CoverItemId is { } cover && ViewAccessChecks.IsBlockedKind(assets, cover, blockedKinds) ? null : value.CoverItemId,
            value.SortOrder, value.ItemCount, value.CreatedAt, value.UpdatedAt, value.SoundtrackPlaylistId);

    internal static ViewGalleryItemPageDto ToContract(ViewGalleryItemPage value) =>
        new(value.Items.Select(item => new ViewGalleryItemDto(
                item.GalleryId, item.ItemId, item.Position, item.AddedAt)).ToList(),
            value.NextPosition, value.NextItemId, value.HasMore);

    internal static AddViewGalleryItemsResponseDto ToContract(AddViewGalleryItemsResult value) =>
        new(value.Added, value.AlreadyPresent);

    internal static ViewGalleryShareDto ToContract(ViewGalleryShare value) =>
        new(value.GalleryId, value.ProfileId, value.Permission, value.SharedAt);

    internal static ViewPersonalSpaceAdminReviewDto ToAdminReview(
        Guid profileId,
        ViewPersonalSpace space,
        IReadOnlyList<ViewSource> sources,
        IReadOnlyList<ViewDevice> devices,
        ViewStorageService storage) =>
        new(
            profileId,
            new ViewPersonalSpaceAdminDto(
                space.Id, storage.GetProfileRoot(space), space.CreatedAt, space.UpdatedAt),
            sources.Select(source => ToAdminSource(space, source, storage)).ToList(),
            devices.Select(device => new ViewDeviceAdminDto(
                device.Id,
                device.SourceId,
                device.Name,
                device.Make,
                device.Model,
                device.LastBackupAt,
                BackupStateValue(device.BackupState),
                device.CreatedAt,
                device.UpdatedAt)).ToList());

    internal static ViewSourceAdminDto ToAdminSource(
        ViewPersonalSpace space,
        ViewSource source,
        ViewStorageService storage) => new(
        source.Id,
        SourceTypeValue(source.SourceType),
        source.Name,
        source.StorageMode == ViewSourceStorageMode.Linked ? "linked" : "managed",
        storage.GetSourcePath(space, source),
        source.IncludeSubdirectories,
        source.Enabled,
        source.LastActivityAt,
        source.CreatedAt,
        source.UpdatedAt,
        source.IncludeInTimeline,
        source.ContentKind,
        source.SkippedFileCount,
        source.AddedByProfileId,
        ViewKindAcceptance.IsIntakeSource(source.SourceKey),
        source.KeptInLibraryCount,
        source.FolderOffline);

    internal static ViewSourceAdminDto ToAdminSource(
        ViewSharedSource source,
        ViewStorageService storage) =>
        new(
            source.Id,
            source.SourceType.ToString().ToLowerInvariant(),
            source.Name,
            source.StorageMode.ToString().ToLowerInvariant(),
            storage.GetSharedSourcePath(source),
            source.IncludeSubdirectories,
            source.Enabled,
            source.LastActivityAt,
            source.CreatedAt,
            source.UpdatedAt,
            source.IncludeInTimeline,
            source.ContentKind,
            source.SkippedFileCount,
            source.AddedByProfileId,
            ViewKindAcceptance.IsIntakeSource(source.SourceKey),
            source.KeptInLibraryCount,
            source.FolderOffline);

    private static string SourceTypeValue(ViewSourceType value) => value switch
    {
        ViewSourceType.Folder => "folder",
        ViewSourceType.BrowserUpload => "browser_upload",
        ViewSourceType.DeviceImport => "device_import",
        ViewSourceType.MobileBackup => "mobile_backup",
        ViewSourceType.Network => "network",
        _ => "other",
    };

    private static string BackupStateValue(ViewDeviceBackupState value) => value switch
    {
        ViewDeviceBackupState.Idle => "idle",
        ViewDeviceBackupState.BackingUp => "backing_up",
        ViewDeviceBackupState.Complete => "complete",
        ViewDeviceBackupState.Error => "error",
        _ => "unknown",
    };
}
