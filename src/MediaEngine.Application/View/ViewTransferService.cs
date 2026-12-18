using System.Security.Cryptography;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.View;

internal sealed class ViewTransferService(
    IViewRequestProfileContext identity,
    IViewResourceAuthorizationService authorization,
    IClientAuthorizationRepository devices,
    IAccountRepository accounts,
    IAuthorizationEvaluator evaluator,
    IProfileAccessRepository areas,
    IViewPersonalSpaceRepository spaces,
    IViewResourceStore resources,
    IViewProfileRepository policies,
    ViewUploadRequestService uploads,
    ViewTransferStagingService store,
    TimeProvider clock)
{
    private static bool Supported(ViewTransferRequest request)
    {
        if (request.CompanionOf is null)
        {
            return ViewUploadRequestService.SupportsTransfer(request.FileName);
        }
        var role = ViewLibraryService.CompanionRole(Path.GetExtension(request.FileName).ToLowerInvariant());
        return role is not null && (role != LocalAssetFileRoles.Sidecar || request.TotalBytes <= 16 * 1024 * 1024);
    }

    internal async Task<ViewOutcome<ViewTransferDto>> RunAsync(bool native, CancellationToken ct,
        Guid id = default, ViewTransferRequest? input = null, Stream? body = null,
        long offset = 0, bool commit = false, bool cancel = false)
    {
        var actor = await identity.ResolveAuthorityAsync(ct);
        if (!actor.IsAuthenticated || actor.AccountId is not Guid account || actor.ActiveProfileId is not Guid profile)
        {
            return ViewOutcome.Unauthenticated();
        }

        var target = profile;
        var owner = $"web/{account}/{profile}/{actor.SessionId}";
        long revision = 0;
        if (native)
        {
            if (actor.PrincipalKind != PrincipalKind.DelegatedUserClient || actor.DeviceId is not Guid phone ||
                await devices.GetDeviceAsync(phone, ct) is not { DeviceClass: "mobile", IsActive: true, BackupConfirmed: true, BackupProfileId: Guid chosen } device ||
                device.ApplicationId != actor.ApplicationId || device.AccountId != account || device.ProfileId != profile ||
                !device.Scopes.Split(' ').Contains(ClientApiScopes.ViewUpload) ||
                (input != null && (input.Revision != device.BackupRevision || input.ProfileId != chosen)) ||
                !await uploads.MatchesDestinationAsync(actor, profile, chosen, device.BackupRevision, ct) ||
                await accounts.GetActiveProfileAccessAsync(account, chosen, ct) is null ||
                !(await areas.GetAreasAsync(chosen, ct)).Contains(AccountFeatureId.View))
            {
                return ViewOutcome.Forbid();
            }

            if (input != null && ViewTransferStagingService.Valid(input) &&
                !Supported(input))
            {
                return ViewOutcome.Problem(415, "Unsupported original", "Only photos and personal videos can be backed up.");
            }
            target = chosen;
            revision = device.BackupRevision;
            owner = $"phone/{account}/{phone}/{target}/{revision}";
        }
        else if (actor.PrincipalKind != PrincipalKind.Human || input is { CompanionOf: not null } or { ProfileId: not null } or { Revision: not 0 })
        {
            return ViewOutcome.Forbid();
        }

        // A phone may be the first client to open View. Bootstrap the active scope after
        // checking upload consent, even for a phone without permission to read the timeline.
        if (native && await spaces.GetByOwnerAsync(profile, ct) is null)
        {
            var permission = await evaluator.EvaluateAsync(actor,
                new AuthorizationRequirement(ApplicationPermissionIds.ViewUpload, AccountFeatureId.View, RequiresHumanContext: true),
                new ResourceAuthorizationContext("view-profile", profile.ToString("D"), OwnerProfileId: profile, IsPrivate: true), ct);
            if (!permission.IsAllowed || !(await policies.GetPolicyAsync(profile, ct)).ViewEnabled)
            {
                return ViewOutcome.Forbid();
            }
            await uploads.PrepareSpaceAsync(profile, ct);
        }
        var access = await authorization.AuthorizeAsync(actor,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Upload, null, ViewResourceAction.Contribute), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        Task<bool> Allowed(string name) => uploads.MayTransferAsync(name, native, profile, target, ct);

        async Task<ViewOutcome<ViewUploadResponseDto>> FileAsync(ViewTransferRequest request, Func<Stream> open)
        {
            if (!native)
            {
                return await uploads.UploadAsync(request.FileName, request.TotalBytes, open, ct);
            }

            // Never hold a device lock while reading network bytes or hashing a large original.
            var phone = actor.DeviceId!.Value;
            var gate = ViewUploadRequestService.DestinationGate(phone);
            await gate.WaitAsync(ct);
            try
            {
                if (await devices.GetDeviceAsync(phone, ct) is not { IsActive: true, BackupConfirmed: true } current ||
                    current.BackupRevision != revision || current.BackupProfileId != target || current.ProfileId != profile ||
                    await accounts.GetActiveProfileAccessAsync(account, target, ct) is null)
                {
                    return ViewOutcome.Forbid();
                }
                if (request.CompanionOf != null)
                {
                    if (!await uploads.MatchesDestinationAsync(actor, profile, target, revision, ct) ||
                        !await uploads.MayTransferAsync("photo.jpg", true, profile, target, ct))
                    {
                        return ViewOutcome.Forbid();
                    }
                    return await uploads.FileCompanionAsync(target, request, open, ct);
                }

                var filed = await uploads.UploadAsync(request.FileName, request.TotalBytes, open, ct, revision);
                if (!filed.IsOk)
                {
                    return filed;
                }

                // Duplicates may resolve to an older copy. Reopen the destination's indexed
                // original and verify it independently of the bytes in the transfer folder.
                var space = await spaces.GetByOwnerAsync(target, ct);
                var original = space is null ? null : await resources.ResolveContentAsync(
                    filed.Value!.ItemId, LocalAssetFileRoles.Primary,
                    new ResolvedViewScope(ViewScopeKind.Mine, target, new HashSet<Guid> { space.LibraryId }), ct);
                if (original is null || original.OwnerProfileId != target || original.ByteSize != request.TotalBytes)
                {
                    return ViewOutcome.Problem(503, "Indexing pending", "Check the original again after indexing finishes.");
                }
                await using var stored = File.OpenRead(original.FilePath);
                if (stored.Length != request.TotalBytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(stored, ct)) != request.Sha256)
                {
                    return ViewOutcome.Problem(503, "Verification failed", "Check the stored original before retrying.");
                }
                return filed;
            }
            finally
            {
                gate.Release();
            }
        }

        var result = await store.RunAsync(account, owner, id, input, body, offset, cancel, commit ? FileAsync : null, Allowed, ct);
        if (native && result.IsOk && (input != null || commit))
        {
            await devices.RecordBackupProgressAsync(actor.DeviceId!.Value, revision, clock.GetUtcNow(), result.Value!.Complete, ct);
        }
        return result;
    }
}
