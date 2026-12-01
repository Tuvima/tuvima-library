using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.View;

namespace MediaEngine.Api.Services.View;

public sealed class ViewSharedContributionService(
    IDatabaseConnection database,
    ILocalAssetRepository assets,
    IViewProfileRepository policies,
    ViewSharedTransferService transfers,
    IAuthorizationEvaluator authorization,
    IViewSharedContributionQueue queue,
    IAccountAccessDecisionService decisions,
    IAuthorizationAuditWriter audit)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Who may review contributions: a server administrator (any household) or a household administrator (their own
    /// household only). Both need the administrator PIN unlocked when they turned that protection on.
    /// </summary>
    private enum ReviewerKind { None, Household, Server }

    private sealed record Reviewer(ReviewerKind Kind, Guid? HouseholdId)
    {
        public static Reviewer None { get; } = new(ReviewerKind.None, null);
        public bool IsReviewer => Kind != ReviewerKind.None;
    }

    public async Task<ViewSharedContributionPreviewDto> PreviewAsync(
        RequestAuthority authority,
        ViewSharedContributionPreviewRequest request,
        CancellationToken ct = default)
    {
        var (actorProfileId, _) = await RequireActorAsync(authority, review: false, lookupReviewer: false, ct);
        await RequireSubmitAsync(actorProfileId, ct);
        return PreviewForActor(actorProfileId, await BlockedKindsAsync(actorProfileId, ct), request, ct);
    }

    private ViewSharedContributionPreviewDto PreviewForActor(
        Guid actorProfileId,
        IReadOnlyList<string> blockedKinds,
        ViewSharedContributionPreviewRequest request,
        CancellationToken ct)
    {
        var itemIds = NormalizeItems(request.ItemIds);
        var previews = new List<ViewSharedTransferPreviewDto>(itemIds.Count);
        foreach (var itemId in itemIds)
        {
            var item = assets.Find(itemId, ct) ?? throw new KeyNotFoundException("A selected View item was not found.");
            if (!CanSend(actorProfileId, item))
            {
                throw new KeyNotFoundException("A selected View item was not found.");
            }

            // A profile without a kind (Photos, Personal videos or Documents) cannot send an item of that kind. Only the
            // owner is told why (the item is theirs); anyone else in the household gets the same answer as for an item
            // that does not exist.
            if (item.ContentKind is { } itemKind && blockedKinds.Contains(itemKind))
            {
                throw item.OwnerProfileId == actorProfileId
                    ? new UnauthorizedAccessException(KindNotAvailable(itemKind))
                    : new KeyNotFoundException("A selected View item was not found.");
            }

            // Someone else's photo is shared as a copy: the owner's original always stays in their own space.
            var preview = transfers.Preview(itemId, request.DestinationKind, request.FolderName, ct,
                copyOnly: item.OwnerProfileId != actorProfileId);
            if (!preview.AlreadyShared)
            {
                previews.Add(preview);
            }
        }

        if (previews.Count == 0)
        {
            throw new InvalidOperationException("Every selected item is already in the Shared Library.");
        }

        return BuildPreview(previews, request.DestinationKind, request.FolderName);
    }

    public async Task<ViewSharedContributionDto> SubmitAsync(
        RequestAuthority authority,
        ViewSharedContributionSubmitRequest request,
        CancellationToken ct = default)
    {
        var (actorProfileId, _) = await RequireActorAsync(authority, review: false, lookupReviewer: false, ct);
        return await SubmitCoreAsync(actorProfileId, request, requireSubmitPermission: true, ct);
    }

    private async Task<ViewSharedContributionDto> SubmitCoreAsync(
        Guid actorProfileId,
        ViewSharedContributionSubmitRequest request,
        bool requireSubmitPermission,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 100)
        {
            throw new ArgumentException("An idempotency key of 1 to 100 characters is required.");
        }

        var previewRequest = new ViewSharedContributionPreviewRequest(
            request.ItemIds, request.DestinationKind, request.FolderName);
        if (requireSubmitPermission)
        {
            await RequireSubmitAsync(actorProfileId, ct);
        }

        var preview = PreviewForActor(actorProfileId, await BlockedKindsAsync(actorProfileId, ct), previewRequest, ct);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(preview.PreviewRevision),
                Encoding.UTF8.GetBytes(request.PreviewRevision ?? string.Empty)))
        {
            throw new InvalidOperationException("The selected files changed after preview. Review the contribution again.");
        }

        var existing = FindByIdempotency(actorProfileId, request.IdempotencyKey.Trim(), ct);
        if (existing.HasValue)
        {
            return await GetRequiredForProfileAsync(actorProfileId, existing.Value, false, Reviewer.None, ct);
        }

        var contributionId = Guid.NewGuid();
        var contributorName = GetProfileName(actorProfileId, ct);
        var now = DateTimeOffset.UtcNow;
        await database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            foreach (var itemPreview in preview.Items)
            {
                var alreadyPending = ViewSharedContributionStoreRepository.CountPendingForItem(
                    connection, transaction, itemPreview.ItemId, actorProfileId, token);
                if (alreadyPending > 0)
                {
                    throw new InvalidOperationException("A selected item already has a pending Shared Library contribution.");
                }
            }
            ViewSharedContributionStoreRepository.InsertContribution(
                connection, transaction, contributionId, actorProfileId, contributorName, preview.DestinationKind,
                preview.DestinationLabel, NullIfWhiteSpace(request.Note), request.IdempotencyKey.Trim(), now, token);

            for (var index = 0; index < preview.Items.Count; index++)
            {
                var itemPreview = preview.Items[index];
                ViewSharedContributionStoreRepository.InsertContributionItem(
                    connection, transaction, contributionId, itemPreview.ItemId, actorProfileId, contributorName, index,
                    itemPreview.Operation, JsonSerializer.Serialize(itemPreview, JsonOptions), now, token);
            }
            InsertEvent(connection, transaction, contributionId, actorProfileId, contributorName,
                "submitted", $"{preview.Items.Count} item(s) submitted.", now, token);
            return true;
        }, ct);
        return await GetRequiredForProfileAsync(actorProfileId, contributionId, false, Reviewer.None, ct);
    }

    public async Task<ViewSharedContributionDto> AddDirectAsync(
        RequestAuthority authority, ViewSharedDirectAddRequest request, CancellationToken ct = default)
    {
        var (actorProfileId, reviewer) = await RequireActorAsync(authority, review: true, lookupReviewer: true, ct);
        var preview = PreviewForActor(actorProfileId, await BlockedKindsAsync(actorProfileId, ct),
            new ViewSharedContributionPreviewRequest(request.ItemIds, request.DestinationKind, request.FolderName), ct);
        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? Guid.NewGuid().ToString("N") : request.IdempotencyKey.Trim();
        var pending = await SubmitCoreAsync(actorProfileId, new ViewSharedContributionSubmitRequest(
            request.ItemIds, request.DestinationKind, request.FolderName, request.Note,
            preview.PreviewRevision, key), requireSubmitPermission: false, ct);
        if (pending.Status != "pending")
        {
            return pending;
        }

        await UpdateDecisionAsync(pending.Id, pending.Revision, "accepted", actorProfileId,
            GetProfileName(actorProfileId, ct), "Added directly by a household administrator.",
            pending.DestinationKind, pending.DestinationLabel, ct);
        await queue.EnqueueAsync(pending.Id, ct);
        return await GetRequiredForProfileAsync(actorProfileId, pending.Id, true, reviewer, ct);
    }

    public async Task<ViewSharedContributionPageDto> ListAsync(
        RequestAuthority authority, string mode, string? status, int offset, int limit,
        CancellationToken ct = default)
    {
        if (offset < 0 || limit is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        if (!string.Equals(mode, "mine", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mode, "review", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Contribution mode must be mine or review.", nameof(mode));
        }

        var review = string.Equals(mode, "review", StringComparison.OrdinalIgnoreCase);
        var (actorProfileId, reviewer) = await RequireActorAsync(authority, review, lookupReviewer: true, ct);
        var policy = await policies.GetPolicyAsync(actorProfileId, ct);

        var normalizedStatus = NormalizeStatusFilter(status);
        var blockedKinds = policy.BlockedContentKinds;
        using var connection = database.CreateConnection();
        var ids = ViewSharedContributionStoreRepository.QueryContributionIds(
            connection, review, reviewer.Kind == ReviewerKind.Server, reviewer.HouseholdId, actorProfileId,
            normalizedStatus, blockedKinds, limit + 1, offset, ct);
        var hasMore = ids.Count > limit;
        if (hasMore)
        {
            ids.RemoveAt(ids.Count - 1);
        }

        var rows = new List<ViewSharedContributionDto>(ids.Count);
        foreach (var id in ids)
        {
            if (Read(connection, id, blockedKinds, ct) is { } row)
            {
                rows.Add(row);
            }
        }

        return new(rows, offset, hasMore, policy.SubmitToSharedLibrary, reviewer.IsReviewer);
    }

    public async Task<ViewSharedContributionDto> GetRequiredAsync(
        RequestAuthority authority, Guid contributionId, bool requireReview = false,
        CancellationToken ct = default)
    {
        var (actorProfileId, reviewer) = await RequireActorAsync(authority, requireReview, lookupReviewer: true, ct);
        return await GetRequiredForProfileAsync(actorProfileId, contributionId, requireReview, reviewer, ct,
            (authority, "open"));
    }

    /// <param name="audited">
    /// Set on the first read of a request. When a server administrator reaches into another household's
    /// contribution it is recorded (who, what, which household), the same way "Other people" viewing is.
    /// </param>
    private async Task<ViewSharedContributionDto> GetRequiredForProfileAsync(
        Guid actorProfileId, Guid contributionId, bool requireReview, Reviewer reviewer, CancellationToken ct,
        (RequestAuthority Authority, string Action)? audited = null)
    {
        ct.ThrowIfCancellationRequested();
        var blockedKinds = await BlockedKindsAsync(actorProfileId, ct);
        using var connection = database.CreateConnection();
        // A contribution that holds only items of a kind the profile may not use does not exist as far as it can tell.
        var contribution = Read(connection, contributionId, blockedKinds, ct) ?? throw new KeyNotFoundException();
        var submitterHousehold = contribution.SubmittedByProfileId is { } submitter
            ? ViewSharedContributionStoreRepository.QueryHouseholdOfProfile(connection, submitter)
            : null;
        var canReview = reviewer.Kind switch
        {
            ReviewerKind.Server => true,
            // A household administrator reviews what people in their own household submitted, nothing else.
            ReviewerKind.Household => submitterHousehold is { } household && household == reviewer.HouseholdId,
            _ => false,
        };
        if ((requireReview && !canReview)
            || (!canReview && contribution.SubmittedByProfileId != actorProfileId))
        {
            throw new KeyNotFoundException("This contribution is unavailable.");
        }

        // Deciding or retrying acts on every item, so a reviewer who cannot see some of them may not do it.
        if (requireReview && contribution.IncludesHiddenItems)
        {
            throw new UnauthorizedAccessException(DocumentsNotAvailable);
        }

        if (audited is { } access && reviewer.Kind == ReviewerKind.Server && submitterHousehold != reviewer.HouseholdId)
        {
            await audit.WriteAsync(new AuthorizationAuditEvent(
                "view.admin_other_household_contribution",
                DateTimeOffset.UtcNow,
                access.Authority.AccountId,
                access.Authority.ActiveProfileId,
                null,
                "view_shared_contribution",
                contributionId.ToString("D"),
                new Dictionary<string, string?>
                {
                    ["action"] = access.Action,
                    ["household_id"] = submitterHousehold?.ToString("D"),
                }), ct);
        }

        return contribution;
    }

    /// <summary>True when both profiles live in the same household (a profile with no household matches nobody).</summary>
    private static bool InSameHousehold(System.Data.IDbConnection connection, Guid? profileId, Guid otherProfileId) =>
        profileId is { } first
        && ViewSharedContributionStoreRepository.InSameHousehold(connection, first, otherProfileId);

    /// <summary>
    /// A household member can send their own items, and any visible (not hidden) item in the Personal Space of
    /// someone in their household. Anyone else's item looks like it does not exist.
    /// </summary>
    private bool CanSend(Guid actorProfileId, LocalAssetDto item)
    {
        if (item.OwnerProfileId is not { } owner)
        {
            return false;
        }

        if (owner == actorProfileId)
        {
            return true;
        }

        if (item.Hidden)
        {
            return false;
        }

        using var connection = database.CreateConnection();
        return InSameHousehold(connection, owner, actorProfileId);
    }

    public async Task<ViewSharedContributionDto> CancelAsync(
        RequestAuthority authority, Guid contributionId, int expectedRevision,
        CancellationToken ct = default)
    {
        var (actorProfileId, _) = await RequireActorAsync(authority, review: false, lookupReviewer: false, ct);
        var current = await GetRequiredForProfileAsync(actorProfileId, contributionId, false, Reviewer.None, ct);
        if (current.SubmittedByProfileId != actorProfileId)
        {
            throw new UnauthorizedAccessException("Only the contributor can cancel this submission.");
        }

        if (current.Status != "pending")
        {
            throw new InvalidOperationException("Only a pending contribution can be cancelled.");
        }

        await UpdateDecisionAsync(contributionId, expectedRevision, "cancelled", actorProfileId,
            current.SubmittedByName, null, null, null, ct);
        return await GetRequiredForProfileAsync(actorProfileId, contributionId, false, Reviewer.None, ct);
    }

    public async Task<ViewSharedContributionDto> DecideAsync(
        RequestAuthority authority, Guid contributionId, ViewSharedContributionDecisionRequest request,
        CancellationToken ct = default)
    {
        var (actorProfileId, reviewer) = await RequireActorAsync(authority, review: true, lookupReviewer: true, ct);
        var current = await GetRequiredForProfileAsync(actorProfileId, contributionId, true, reviewer, ct,
            (authority, "decide"));
        if (current.Status != "pending")
        {
            throw new InvalidOperationException("This contribution is no longer pending.");
        }

        var decision = request.Decision.Trim().ToLowerInvariant();
        if (decision is not ("accepted" or "declined"))
        {
            throw new ArgumentException("Decision must be accepted or declined.");
        }

        if (decision == "accepted")
        {
            if (current.SubmittedByProfileId is not { } contributorId)
            {
                throw new InvalidOperationException("The original contributor is no longer available.");
            }

            await RequireSubmitAsync(contributorId, ct);
            foreach (var contributionItem in current.Items)
            {
                var asset = assets.Find(contributionItem.ItemId, ct);
                if (asset is null || !CanSend(contributorId, asset))
                {
                    throw new InvalidOperationException("A submitted item changed ownership and must be submitted again.");
                }
            }
        }
        var kind = (request.DestinationKind ?? current.DestinationKind).Trim().ToLowerInvariant();
        if (kind is not ("timeline" or "folder"))
        {
            throw new ArgumentException("Destination must be timeline or folder.");
        }

        var label = request.DestinationKind is null ? current.DestinationLabel : NullIfWhiteSpace(request.FolderName);
        if (kind == "folder" && string.IsNullOrWhiteSpace(label))
        {
            throw new ArgumentException("A Shared folder name is required.");
        }

        if (kind == "timeline")
        {
            label = null;
        }

        var reviewerName = GetProfileName(actorProfileId, ct);
        await UpdateDecisionAsync(contributionId, request.ExpectedRevision, decision, actorProfileId,
            reviewerName, request.Reason, kind, label, ct);
        if (decision == "accepted")
        {
            await queue.EnqueueAsync(contributionId, ct);
        }

        return await GetRequiredForProfileAsync(actorProfileId, contributionId, true, reviewer, ct);
    }

    public async Task<ViewSharedContributionDto> RetryAsync(
        RequestAuthority authority, Guid contributionId, int expectedRevision,
        CancellationToken ct = default)
    {
        var (actorProfileId, reviewer) = await RequireActorAsync(authority, review: true, lookupReviewer: true, ct);
        var current = await GetRequiredForProfileAsync(actorProfileId, contributionId, true, reviewer, ct,
            (authority, "retry"));
        if (current.Status != "accepted")
        {
            throw new InvalidOperationException("Only an accepted contribution can be retried.");
        }

        if (current.Revision != expectedRevision)
        {
            throw new InvalidOperationException("This contribution changed. Reload it and try again.");
        }

        await queue.EnqueueAsync(contributionId, ct);
        return await GetRequiredForProfileAsync(actorProfileId, contributionId, true, reviewer, ct);
    }

    public IReadOnlyList<Guid> GetRecoverableIds(CancellationToken ct = default)
    {
        using var connection = database.CreateConnection();
        return ViewSharedContributionStoreRepository.QueryRecoverableIds(
            connection, ViewSharedTransferService.AlreadyInSharedMessage, ct);
    }

    public async Task ProcessAsync(Guid contributionId, CancellationToken ct = default)
    {
        using var readConnection = database.CreateConnection();
        var batch = Read(readConnection, contributionId, blockedKinds: [], ct)!;
        var actorProfileId = ViewSharedContributionStoreRepository.QueryDecidedByProfile(readConnection, contributionId, ct)
            ?? throw new InvalidOperationException("The accepting household administrator is unavailable.");
        foreach (var item in batch.Items.Where(value => value.ItemId != Guid.Empty
            && value.ExecutionState is "waiting" or "failed" or "needs_attention" or "cleanup_pending"
            && value.Error != ViewSharedTransferService.AlreadyInSharedMessage))
        {
            await SetItemStateAsync(item.Id, "transferring", null, ct);
            try
            {
                // Sharing someone else's photo always copies it; the owner's original stays where it is.
                var copyOnly = assets.Find(item.ItemId, ct)?.OwnerProfileId != batch.SubmittedByProfileId;
                var result = await transfers.ExecuteAsync(item.ItemId, actorProfileId,
                    batch.DestinationKind, batch.DestinationLabel, item.Id, ct, copyOnly);
                await SetItemStateAsync(item.Id, result.State, null, ct);
            }
            catch (SharedAlreadyPresentException exception)
            {
                // Refused for good: an exact copy is already there, so retrying cannot help.
                await SetItemStateAsync(item.Id, "failed", exception.Message, CancellationToken.None);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidOperationException or InvalidDataException or KeyNotFoundException)
            {
                await SetItemStateAsync(item.Id, "needs_attention", exception.Message, CancellationToken.None);
            }
        }
    }

    private const string DocumentsNotAvailable = "Documents are not available for this profile.";

    private async Task<IReadOnlyList<string>> BlockedKindsAsync(Guid profileId, CancellationToken ct) =>
        (await policies.GetPolicyAsync(profileId, ct)).BlockedContentKinds;

    private static string KindNotAvailable(string kind) => kind switch
    {
        ViewContentKinds.Documents => DocumentsNotAvailable,
        ViewContentKinds.PersonalVideos => "Personal videos are not available for this profile.",
        _ => "Photos are not available for this profile.",
    };

    private async Task RequireSubmitAsync(Guid profileId, CancellationToken ct)
    {
        var policy = await policies.GetPolicyAsync(profileId, ct);
        if (!policy.ViewEnabled || !policy.SubmitToSharedLibrary)
        {
            throw new UnauthorizedAccessException("Permission to submit to the Shared Library is required.");
        }
    }

    private async Task<(Guid ProfileId, Reviewer Reviewer)> RequireActorAsync(
        RequestAuthority authority, bool review, bool lookupReviewer, CancellationToken ct)
    {
        if (!authority.HasHumanContext || authority.ActiveProfileId is not { } profileId)
        {
            throw new UnauthorizedAccessException("Trusted View authority is required.");
        }

        var requirement = new AuthorizationRequirement(
            authority.HasApplicationContext ? ApplicationPermissionIds.ViewUpload : null,
            AccountFeatureId.View, RequiresHumanContext: true);
        if (!(await authorization.EvaluateAsync(authority, requirement, null, ct)).IsAllowed)
        {
            throw new UnauthorizedAccessException("Trusted View authority is required.");
        }

        var reviewer = review || lookupReviewer
            ? await EvaluateReviewerAsync(authority, ct)
            : Reviewer.None;
        if (review && !reviewer.IsReviewer)
        {
            throw new UnauthorizedAccessException("Household administrator access is required.");
        }

        var policy = await policies.GetPolicyAsync(profileId, ct);
        if (!policy.ViewEnabled || (!review && !reviewer.IsReviewer && !policy.SubmitToSharedLibrary))
        {
            throw new UnauthorizedAccessException("Permission to submit to the Shared Library is required.");
        }

        return (profileId, reviewer);
    }

    private async Task<Reviewer> EvaluateReviewerAsync(RequestAuthority authority, CancellationToken ct)
    {
        if (authority.PrincipalKind != PrincipalKind.Human || !authority.HasHumanContext)
        {
            return Reviewer.None;
        }

        if ((await decisions.EvaluateAdministratorAsync(authority, true, ct)).IsAllowed)
        {
            return new(ReviewerKind.Server, authority.ActiveProfileHouseholdId);
        }

        return !authority.IsEffectiveAdministrator && authority.ActiveProfileHouseholdId is { } household
            && (await decisions.EvaluateHouseholdAdministratorAsync(authority, true, ct)).IsAllowed
            ? new(ReviewerKind.Household, household)
            : Reviewer.None;
    }

    private async Task UpdateDecisionAsync(Guid id, int revision, string status, Guid actorId,
        string actorName, string? reason, string? destinationKind, string? destinationLabel,
        CancellationToken ct)
    {
        var changed = await database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            var affected = ViewSharedContributionStoreRepository.UpdateDecision(
                connection, transaction, id, revision, status, DateTimeOffset.UtcNow, actorId, actorName,
                NullIfWhiteSpace(reason), destinationKind, NullIfWhiteSpace(destinationLabel), token);
            if (affected > 0)
            {
                InsertEvent(connection, transaction, id, actorId, actorName, status,
                    NullIfWhiteSpace(reason), DateTimeOffset.UtcNow, token);
            }

            return affected;
        }, ct);
        if (changed == 0)
        {
            throw new InvalidOperationException("This contribution changed. Reload it and try again.");
        }
    }

    private Task SetItemStateAsync(Guid id, string state, string? error, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            var contributionId = ViewSharedContributionStoreRepository.QueryItemContribution(
                connection, transaction, id, token);
            var now = DateTimeOffset.UtcNow;
            ViewSharedContributionStoreRepository.UpdateItemState(
                connection, transaction, id, contributionId, state, error, now, token);
            InsertEvent(connection, transaction, contributionId, null, "Library",
                $"transfer_{state}", error, now, token);
            return true;
        }, ct);

    private Guid? FindByIdempotency(Guid profileId, string key, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return ViewSharedContributionStoreRepository.QueryIdByIdempotency(connection, profileId, key, ct);
    }

    private string GetProfileName(Guid profileId, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return ViewSharedContributionStoreRepository.QueryProfileName(connection, profileId, ct)
            ?? throw new KeyNotFoundException("The profile was not found.");
    }

    /// <summary>
    /// Reads one contribution. Items of a kind in <paramref name="blockedKinds"/> are left out of the items,
    /// the item count and the log, and <c>IncludesHiddenItems</c> says only that something was left out (never how
    /// many); a contribution that holds nothing else comes back as null.
    /// </summary>
    private static ViewSharedContributionDto? Read(
        System.Data.IDbConnection connection, Guid id, IReadOnlyCollection<string> blockedKinds, CancellationToken ct)
    {
        var row = ViewSharedContributionStoreRepository.QueryContribution(connection, id, ct);
        if (row is null)
        {
            return null;
        }

        var items = ViewSharedContributionStoreRepository.QueryContributionItems(connection, id, ct);
        // Hidden by its View kind (a picture of paper in a Documents folder counts as a document), or by being a document.
        var includeDocuments = !blockedKinds.Contains(ViewContentKinds.Documents);
        bool IsHidden(ViewContributionItemRow value) =>
            (!includeDocuments && value.MediaKind == LocalAssetMediaKinds.Document)
            || (value.ContentKind is { } kind && blockedKinds.Contains(kind));
        var hidden = blockedKinds.Count == 0 ? 0 : items.Count(IsHidden);
        if (hidden > 0 && hidden == items.Count)
        {
            return null;
        }

        var visibleItems = items.Where(value => !IsHidden(value))
            .Select(value => new ViewSharedContributionItemDto(
                value.Id, value.ItemId ?? Guid.Empty, value.Title ?? "Untitled", value.MediaKind, value.Operation,
                value.ExecutionState, value.Error)).ToList();
        var events = ViewSharedContributionStoreRepository.QueryContributionEvents(connection, id, ct)
            .Where(value => hidden == 0 || !value.EventType.StartsWith("transfer_", StringComparison.Ordinal))
            .Select(value => new ViewSharedContributionEventDto(
                value.Id, value.ActorName, value.EventType,
                hidden > 0 && value.EventType == "submitted" ? $"{visibleItems.Count} item(s) submitted." : value.Detail,
                value.OccurredAt)).ToList();
        return new(row.Id, row.SubmittedByProfileId, row.SubmittedByName, row.Status,
            row.DestinationKind, row.DestinationLabel, row.Note, row.Revision,
            row.SubmittedAt, row.DecidedAt, row.DecidedByName, row.DecisionReason, visibleItems, events, hidden > 0);
    }

    private static ViewSharedContributionPreviewDto BuildPreview(
        IReadOnlyList<ViewSharedTransferPreviewDto> items, string destinationKind, string? folderName)
    {
        var kind = destinationKind.Trim().ToLowerInvariant();
        var label = kind == "folder" ? folderName?.Trim() : null;
        var material = string.Join('|', items.OrderBy(value => value.ItemId).Select(value =>
            $"{value.ItemId:N}:{value.Operation}:{value.FileCount}:{value.TotalBytes}:{value.DestinationRoot}"));
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
        return new(revision, items, items.Sum(value => value.FileCount), items.Sum(value => value.TotalBytes),
            items.Count(value => value.Operation == "move"), items.Count(value => value.Operation == "copy"), kind, label);
    }

    private static IReadOnlyList<Guid> NormalizeItems(IReadOnlyList<Guid>? values)
    {
        var result = values?.Where(value => value != Guid.Empty).Distinct().ToList() ?? [];
        if (result.Count is < 1 or > 100)
        {
            throw new ArgumentException("Select between 1 and 100 View items.");
        }

        return result;
    }

    private static string? NormalizeStatusFilter(string? value)
    {
        var normalized = NullIfWhiteSpace(value)?.ToLowerInvariant();
        if (normalized is not null && normalized is not ("pending" or "accepted" or "declined" or "cancelled"))
        {
            throw new ArgumentException("Unsupported contribution status.");
        }

        return normalized;
    }

    private static string? NullIfWhiteSpace(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void InsertEvent(System.Data.IDbConnection connection, System.Data.IDbTransaction transaction,
        Guid contributionId, Guid? actorId, string actorName, string eventType, string? detail,
        DateTimeOffset occurredAt, CancellationToken ct) =>
        ViewSharedContributionStoreRepository.InsertEvent(
            connection, transaction, contributionId, actorId, actorName, eventType, detail, occurredAt, ct);
}
