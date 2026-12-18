using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.LocalAssets.Intake;
using MediaEngine.Application.Security;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;

namespace MediaEngine.Application.View;

/// <summary>
/// A file sent from the browser or a paired phone. Every refusal that depends on who is uploading, and on whose space the file lands in,
/// comes before anything is stored or compared, so no "already there" answer can mention an existing item.
/// </summary>
internal sealed class ViewUploadRequestService(
    IViewRequestProfileContext identity,
    IViewResourceAuthorizationService authorization,
    ViewLibraryService service,
    ViewStorageService storage,
    ViewIntakeFiler filer,
    PhoneBackupProfileService backup,
    IViewProfileRepository policies)
{
    internal static SemaphoreSlim DestinationGate(Guid phone) => PhoneBackupProfileService.Gate(phone);

    internal async Task<bool> MatchesDestinationAsync(RequestAuthority actor, Guid profile, Guid target, long revision, CancellationToken ct) =>
        (await backup.ResolveUploadTargetAsync(actor, profile, ct, revision)).ProfileId == target;

    internal Task PrepareSpaceAsync(Guid profile, CancellationToken ct) => storage.EnsurePersonalSpaceAsync(profile, ct);

    internal static bool SupportsTransfer(ViewTransferRequest request)
    {
        if (request.CompanionOf is null)
        {
            return SupportsTransfer(request.FileName);
        }

        var extension = Path.GetExtension(request.FileName).ToLowerInvariant();
        return ViewLibraryService.CompanionRole(extension) is not null &&
            (extension is not (".xmp" or ".aae") || request.TotalBytes <= 16 * 1024 * 1024);
    }

    internal static bool SupportsTransfer(string name) =>
        ViewLibraryService.CompanionParent(name) is null &&
        ViewLibraryService.OwnKindOfFileName(name) is ViewContentKinds.Photos or ViewContentKinds.PersonalVideos;

    internal async Task<bool> MayTransferAsync(string name, bool native, Guid profile, Guid target, CancellationToken ct)
    {
        if (native && Path.GetExtension(name).ToLowerInvariant() is ".xmp" or ".aae")
        {
            name = "photo.jpg";
        }
        if (!storage.CanReceiveTransfer(native) || !SupportsTransfer(name))
        {
            return false;
        }
        var kind = ViewLibraryService.OwnKindOfFileName(name)!;
        var policy = await policies.GetPolicyAsync(target, ct);
        return policy.ViewEnabled && !policy.BlockedContentKinds.Contains(kind) &&
            (target == profile || !(await policies.GetPolicyAsync(profile, ct)).BlockedContentKinds.Contains(kind));
    }

    internal async Task<ViewOutcome<ViewUploadResponseDto>> FileCompanionAsync(Guid target, ViewTransferRequest request, Func<Stream> open, CancellationToken ct)
    {
        try
        {
            var result = await filer.FileCompanionAsync(target, request, open, ct);
            return result == null
                ? ViewOutcome.Conflict("The original or its companion could not be verified in this personal space.")
                : new ViewUploadResponseDto(result.ItemId, false, result.FilesAdded, result.SourcesAdded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            return ViewOutcome.Problem(503, "Verification pending", "Check the stored original before retrying.");
        }
    }

    public async Task<ViewOutcome<ViewUploadResponseDto>> UploadAsync(string fileName, long length, Func<Stream> openRead, CancellationToken ct, long? backupRevision = null)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Upload, null,
                ViewResourceAction.Contribute), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        // A paired phone can browse as anyone in the household, so its backups always go to the one person
        // chosen for it, never to whoever it is browsing as. Browser uploads keep using the signed-in person.
        if (PhoneBackupProfileService.IsPairedApp(authority) && backupRevision is null)
        {
            return ViewOutcome.Forbid();
        }

        var requesterProfileId = profileId;
        var target = await backup.ResolveUploadTargetAsync(authority, profileId, ct, backupRevision);
        if (target.ProfileId is not { } targetProfileId)
        {
            return ViewOutcome.Conflict(PhoneBackupProfileService.ChooseBackupProfileCode,
                "Choose whose photos this phone backs up in the app.");
        }

        if (targetProfileId != profileId && !(await policies.GetPolicyAsync(targetProfileId, ct)).ViewEnabled)
        {
            return ViewOutcome.Conflict("backup_profile_view_off", "View is turned off for the person this phone backs up.");
        }

        // A document is refused before anything is stored or compared, for a person who may not use Documents and
        // for the person whose space it would land in, so no "already there" answer can mention an existing one.
        if (ViewLibraryService.IsDocumentFileName(fileName)
            && (!await ViewAccessChecks.MayUseDocumentsAsync(authority, policies, ct)
                || !(await policies.GetPolicyAsync(targetProfileId, ct)).DocumentsEnabled))
        {
            return ViewRefusals.DocumentsRefused();
        }

        // Photos and personal videos have a permission of their own, checked the same way for the person uploading and
        // for the person whose space it would land in.
        if (ViewLibraryService.OwnKindOfFileName(fileName) is ViewContentKinds.Photos or ViewContentKinds.PersonalVideos)
        {
            var uploadKind = ViewLibraryService.OwnKindOfFileName(fileName)!;
            if ((await policies.GetPolicyAsync(requesterProfileId, ct)).BlockedContentKinds.Contains(uploadKind)
                || (await policies.GetPolicyAsync(targetProfileId, ct)).BlockedContentKinds.Contains(uploadKind))
            {
                return ViewRefusals.KindRefused(uploadKind);
            }
        }

        profileId = targetProfileId;

        await storage.EnsurePersonalSpaceAsync(profileId, ct);

        if (length <= 0)
        {
            return ViewOutcome.BadRequest("No file was uploaded.");
        }

        try
        {
            await using var input = openRead();
            // Photos and personal videos go through the one filer: checked, dated, filed by day and checked for an exact copy.
            // The item is recorded as added by the profile making the request, even when a paired phone's backup lands in
            // someone else's space.
            if (ViewLibraryService.OwnKindOfFileName(fileName) is ViewContentKinds.Photos or ViewContentKinds.PersonalVideos)
            {
                var filed = await filer.FileUploadAsync(profileId, fileName, input, requesterProfileId, ct, mobile: backupRevision.HasValue);
                return filed.Outcome switch
                {
                    IntakeOutcomes.Rejected => ViewOutcome.Unprocessable(
                        $"\"{filed.FileName}\" was not added: it is {filed.ReasonText}. It is kept in the Rejected area for a while."),
                    IntakeOutcomes.Deferred => ViewOutcome.Problem(503, "Not filed yet",
                        filed.ReasonText ?? "The file could not be filed yet."),
                    IntakeOutcomes.Duplicate => new ViewUploadResponseDto(
                        filed.ItemId ?? Guid.Empty, false, 0, 0, IntakeOutcomes.Duplicate,
                        $"\"{filed.FileName}\" is already in your library."),
                    _ => new ViewUploadResponseDto(
                        filed.ItemId ?? Guid.Empty, filed.ItemAdded, filed.FilesAdded, filed.SourcesAdded),
                };
            }

            var result = await service.UploadAsync(profileId, fileName, input, ct, requesterProfileId);
            return new ViewUploadResponseDto(
                result.ItemId, result.ItemAdded, result.FilesAdded, result.SourcesAdded);
        }
        catch (IntakeRefusedException refused)
        {
            return ViewOutcome.Problem(refused.StatusCode, "Not added", refused.Message);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException)
        {
            return ViewOutcome.BadRequest(exception.Message);
        }
    }
}
