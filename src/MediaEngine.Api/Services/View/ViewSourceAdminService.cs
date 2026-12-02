using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Api.Services.View;

/// <summary>
/// The administrator's review and changes of the folders View reads: one person's Personal Space sources and the Shared Library's. Each
/// action answers in the order of its checks (the profile, then the request's fields, then the folder) and tells the indexing service
/// whenever the list of sources changes.
/// </summary>
internal sealed class ViewSourceAdminService(
    IProfileService profiles,
    IViewPersonalSpaceRepository spaces,
    ViewStorageService storage,
    ViewSourceIndexingHostedService indexing,
    IViewProfileRepository policies,
    ServerFolderBrowserService folders,
    IViewRequestProfileContext identity,
    ViewSharedSourceService sharedSources,
    ViewLibraryService viewLibrary)
{
    public async Task<ViewOutcome<ViewPersonalSpaceAdminReviewDto>> GetProfileSourcesAsync(Guid profileId, CancellationToken ct)
    {
        if (await profiles.GetProfileAsync(profileId, ct) is null)
        {
            return ViewOutcome.NotFound($"Profile '{profileId}' not found.");
        }

        var space = await spaces.GetByOwnerAsync(profileId, ct);
        if (space is null)
        {
            return new ViewPersonalSpaceAdminReviewDto(profileId, null, [], []);
        }

        var sources = await spaces.GetSourcesAsync(space.Id, ct);
        var devices = await spaces.GetDevicesAsync(space.Id, ct);
        return ViewContractMapper.ToAdminReview(profileId, space, sources, devices, storage);
    }

    /// <param name="hiddenVaultFolderRoots">The Vault's folders this request must not see, asked only when the request names a folder.</param>
    public async Task<ViewOutcome<ViewSourceAdminDto>> CreateProfileSourceAsync(Guid profileId, CreateViewSourceRequest request,
        Func<CancellationToken, ValueTask<IReadOnlyCollection<string>>> hiddenVaultFolderRoots, CancellationToken ct)
    {
        if (await profiles.GetProfileAsync(profileId, ct) is null)
        {
            return ViewOutcome.NotFound($"Profile '{profileId}' not found.");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return ViewOutcome.BadRequest("A source name is required.");
        }

        if (!(await policies.GetPolicyAsync(profileId, ct)).ViewEnabled)
        {
            return ViewOutcome.BadRequest("Enable View for this profile before adding a source.");
        }

        if (request.StorageMode is not ("linked" or "managed"))
        {
            return ViewOutcome.BadRequest("Choose managed or linked storage.");
        }

        if (!ViewContentKinds.IsValid(request.ContentKind))
        {
            return ViewOutcome.BadRequest("Choose what the folder holds: photos, personal_videos or documents.");
        }

        // The folder records who added it; every file found in it is tagged with that profile.
        var addedBy = (await identity.ResolveAuthorityAsync(ct)).ActiveProfileId;
        try
        {
            if (!string.IsNullOrWhiteSpace(request.Path))
            {
                var validation = folders.Validate(new ValidateServerFolderRequest
                {
                    ManualPath = request.Path,
                    SelectionMode = ServerFolderSelectionModes.PersonalSpaceExisting,
                }, await hiddenVaultFolderRoots(ct));
                if (!validation.CanSelect)
                {
                    return ViewOutcome.BadRequest(validation.Issues.First(x => x.Severity == "error").Message);
                }
            }
            var space = await storage.EnsurePersonalSpaceAsync(profileId, ct);
            var source = string.Equals(request.StorageMode, "linked", StringComparison.OrdinalIgnoreCase)
                ? await storage.AddLinkedSourceAsync(space, request.Name, request.Path ?? string.Empty,
                    request.IncludeSubdirectories, ct, request.ContentKind!, addedBy)
                    : string.IsNullOrWhiteSpace(request.Path)
                    ? await storage.EnsureManagedSourceAsync(space, request.Name, ViewSourceType.Folder,
                        $"managed:{Guid.NewGuid():N}", ct, request.ContentKind!, addedBy)
                    : await storage.ImportFolderAsync(space, request.Name, request.Path, ct, request.ContentKind!, addedBy);
            if (source.IncludeInTimeline != request.IncludeInTimeline)
            {
                source = await storage.UpdateSourceAsync(space, source with { IncludeInTimeline = request.IncludeInTimeline }, ct);
            }

            await indexing.RefreshSourcesAsync(ct);
            // The hosted worker owns reconciliation and its cancellation lifetime.
            indexing.RequestReconcile(space.LibraryId);
            return ViewContractMapper.ToAdminSource(space, source, storage);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                           or IOException or UnauthorizedAccessException or NotSupportedException or ServerFolderAccessException)
        {
            return ViewOutcome.Unprocessable(exception.Message);
        }
    }

    public async Task<ViewOutcome<ViewSourceAdminDto>> UpdateProfileSourceAsync(Guid profileId, Guid sourceId, UpdateViewSourceRequest request, CancellationToken ct)
    {
        var space = await spaces.GetByOwnerAsync(profileId, ct);
        var source = space is null ? null : (await spaces.GetSourcesAsync(space.Id, ct))
            .FirstOrDefault(candidate => candidate.Id == sourceId);
        if (space is null || source is null)
        {
            return ViewOutcome.Missing();
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return ViewOutcome.BadRequest("A source name is required.");
        }

        if (request.ContentKind is not null && !ViewContentKinds.IsValid(request.ContentKind))
        {
            return ViewOutcome.BadRequest("Choose what the folder holds: photos, personal_videos or documents.");
        }

        // The built-in upload source takes pictures and videos whatever its stored kind says, so its kind stays put.
        var contentKind = request.ContentKind is null || ViewKindAcceptance.IsIntakeSource(source.SourceKey)
            ? source.ContentKind
            : request.ContentKind;
        var kindChanged = !string.Equals(contentKind, source.ContentKind, StringComparison.Ordinal);
        source = await spaces.UpsertSourceAsync(source with
        {
            Name = request.Name.Trim(),
            Enabled = request.Enabled,
            IncludeInTimeline = request.IncludeInTimeline,
            ContentKind = contentKind,
        }, ct);
        await indexing.RefreshSourcesAsync(ct);
        if (kindChanged)
        {
            // Items already indexed were re-sorted by the update itself (accepted ones took the new kind, the rest left
            // the index; files on disk are untouched). A scan picks up files the new kind now accepts.
            indexing.RequestReconcile(space.LibraryId);
        }

        return ViewContractMapper.ToAdminSource(space, source, storage);
    }

    public async Task<ViewOutcome<ViewDone>> DeleteProfileSourceAsync(Guid profileId, Guid sourceId, CancellationToken ct)
    {
        var space = await spaces.GetByOwnerAsync(profileId, ct);
        if (space is null)
        {
            return ViewOutcome.Missing();
        }

        var source = (await spaces.GetSourcesAsync(space.Id, ct))
            .FirstOrDefault(candidate => candidate.Id == sourceId);
        if (source is null)
        {
            return ViewOutcome.Missing();
        }

        if (string.Equals(source.SourceKey, "builtin:browser-uploads", StringComparison.OrdinalIgnoreCase))
        {
            return ViewOutcome.Conflict("The built-in browser upload source cannot be detached.");
        }

        if (!await spaces.DeleteSourceAsync(space.Id, sourceId, ct))
        {
            return ViewOutcome.Missing();
        }

        await indexing.RefreshSourcesAsync(ct);
        return ViewOutcome.NoContent();
    }

    public async Task<ViewOutcome<LocalAssetScanResultDto>> ReconcileProfileAsync(Guid profileId, CancellationToken ct)
    {
        var space = await spaces.GetByOwnerAsync(profileId, ct);
        return space is null || await viewLibrary.ScanAsync(space.LibraryId, ct) is not { } result
            ? ViewOutcome.Missing()
            : result;
    }

    public async Task<ViewOutcome<IReadOnlyList<ViewSourceAdminDto>>> GetSharedSourcesAsync(CancellationToken ct) =>
        (await sharedSources.GetSourcesAsync(ct))
            .Select(source => ViewContractMapper.ToAdminSource(source, storage)).ToList();

    public async Task<ViewOutcome<ViewSourceAdminDto>> CreateSharedSourceAsync(CreateViewSourceRequest request,
        Func<CancellationToken, ValueTask<IReadOnlyCollection<string>>> hiddenVaultFolderRoots, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return ViewOutcome.BadRequest("A source name is required.");
        }

        if (request.StorageMode is not ("linked" or "managed"))
        {
            return ViewOutcome.BadRequest("Choose managed or linked storage.");
        }

        if (!ViewContentKinds.IsValid(request.ContentKind))
        {
            return ViewOutcome.BadRequest("Choose what the folder holds: photos, personal_videos or documents.");
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(request.Path))
            {
                var validation = folders.Validate(new ValidateServerFolderRequest
                {
                    ManualPath = request.Path,
                    SelectionMode = ServerFolderSelectionModes.PersonalSpaceExisting,
                }, await hiddenVaultFolderRoots(ct));
                if (!validation.CanSelect)
                {
                    return ViewOutcome.BadRequest(validation.Issues.First(issue => issue.Severity == "error").Message);
                }
            }
            var source = await sharedSources.CreateAsync(request, ct,
                (await identity.ResolveAuthorityAsync(ct)).ActiveProfileId);
            await indexing.RefreshSourcesAsync(ct);
            indexing.RequestReconcile(source.LibraryId);
            return ViewContractMapper.ToAdminSource(source, storage);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                           or IOException or UnauthorizedAccessException
                                           or DirectoryNotFoundException or NotSupportedException
                                           or ServerFolderAccessException)
        {
            return ViewOutcome.Unprocessable(exception.Message);
        }
    }

    public async Task<ViewOutcome<ViewSourceAdminDto>> UpdateSharedSourceAsync(Guid sourceId, UpdateViewSourceRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return ViewOutcome.BadRequest("A source name is required.");
        }

        var source = await sharedSources.UpdateAsync(sourceId, request, ct);
        if (source is null)
        {
            return ViewOutcome.Missing();
        }

        await indexing.RefreshSourcesAsync(ct);
        return ViewContractMapper.ToAdminSource(source, storage);
    }

    public async Task<ViewOutcome<ViewDone>> DeleteSharedSourceAsync(Guid sourceId, CancellationToken ct)
    {
        var outcome = await sharedSources.DeleteAsync(sourceId, ct);
        if (outcome == ViewSharedSourceDeleteOutcome.NotFound)
        {
            return ViewOutcome.Missing();
        }

        if (outcome == ViewSharedSourceDeleteOutcome.Protected)
        {
            return ViewOutcome.Conflict("Built-in Shared Library sources cannot be detached.");
        }

        if (outcome == ViewSharedSourceDeleteOutcome.HasIndexedFiles)
        {
            return ViewOutcome.Conflict("Detach requires an empty Shared source; move or remove its indexed files first.");
        }

        await indexing.RefreshSourcesAsync(ct);
        return ViewOutcome.NoContent();
    }
}
