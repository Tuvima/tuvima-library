using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the View query text that moved from the shells in <c>Services/View</c> into the blueprints in
/// <c>src/MediaEngine.Storage/View</c>: the arguments each shell hands every blueprint call (the reads themselves are exercised
/// through the shells by the View suites, and the shells keep their own connections and transactions).
/// </summary>
public sealed class ViewBlueprintPinTests
{
    [Theory]
    [InlineData("ViewOtherPeopleService.cs", "ViewOtherPeopleReadRepository.QueryLatestOpening(connection, OpenedEventType, accountId, subjectType, subjectId, ct)")]
    [InlineData("ViewOtherPeopleService.cs", "ViewOtherPeopleReadRepository.QueryHouseholdOfProfile(connection, active, ct)")]
    [InlineData("ViewOtherPeopleService.cs", "ViewOtherPeopleReadRepository.QueryOtherPeople(connection, own, ct)")]
    [InlineData("ViewOtherPeopleService.cs", "ViewOtherPeopleReadRepository.QueryHouseholdOfProfile(connection, activeProfile, ct)")]
    [InlineData("ViewOtherPeopleService.cs", "ViewOtherPeopleReadRepository.QueryOpenings(connection, OpenedEventType, PersonalSubject, SharedSubject, household?.ToString(\"D\"), includesSharedLibrary, activeProfile.ToString(\"D\"), page.Limit + 1, page.Offset, ct)")]
    [InlineData("ViewPersistenceAdapters.cs", "ViewPersistenceReadRepository.CountHouseholds(connection, ct) == 0")]
    [InlineData("ViewPersistenceAdapters.cs", "ViewPersistenceReadRepository.IsSharedLibraryAsset(connection, item.Id, ct)")]
    [InlineData("ViewPersistenceAdapters.cs", "ViewPersistenceReadRepository.QueryItemOwners(connection, chunk, ct)")]
    [InlineData("ViewPersistenceAdapters.cs", "ViewPersistenceReadRepository.QuerySharedLibraryItems(connection, chunk, ct)")]
    [InlineData("ViewPersistenceAdapters.cs", "ViewPersistenceReadRepository.QueryItemsWithContent(connection, chunk, role, ct)")]
    [InlineData("ViewPersistenceAdapters.cs", "ViewPersistenceReadRepository.QueryAuthorizedContent(connection, itemId, role, scope.LibraryIds.Single(), ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.CountPendingForItem(connection, transaction, itemPreview.ItemId, actorProfileId, token)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.InsertContribution(connection, transaction, contributionId, actorProfileId, contributorName, preview.DestinationKind, preview.DestinationLabel, NullIfWhiteSpace(request.Note), request.IdempotencyKey.Trim(), now, token)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.InsertContributionItem(connection, transaction, contributionId, itemPreview.ItemId, actorProfileId, contributorName, index, itemPreview.Operation, JsonSerializer.Serialize(itemPreview, JsonOptions), now, token)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryContributionIds(connection, review, reviewer.Kind == ReviewerKind.Server, reviewer.HouseholdId, actorProfileId, normalizedStatus, blockedKinds, limit + 1, offset, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryHouseholdOfProfile(connection, submitter)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.InSameHousehold(connection, first, otherProfileId)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryRecoverableIds(connection, ViewSharedTransferService.AlreadyInSharedMessage, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryDecidedByProfile(readConnection, contributionId, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.UpdateDecision(connection, transaction, id, revision, status, DateTimeOffset.UtcNow, actorId, actorName, NullIfWhiteSpace(reason), destinationKind, NullIfWhiteSpace(destinationLabel), token)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryItemContribution(connection, transaction, id, token)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.UpdateItemState(connection, transaction, id, contributionId, state, error, now, token)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryIdByIdempotency(connection, profileId, key, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryProfileName(connection, profileId, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryContribution(connection, id, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryContributionItems(connection, id, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.QueryContributionEvents(connection, id, ct)")]
    [InlineData("ViewSharedContributionService.cs", "ViewSharedContributionStoreRepository.InsertEvent(connection, transaction, contributionId, actorId, actorName, eventType, detail, occurredAt, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QuerySharedLibraryOfProfile(connection, profileId, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.IsInSharedAssets(connection, itemId, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.UpsertPlannedTransfer(connection, transaction, transferId, itemId, contributionItemId, preview.Operation, sourceManifest, destinationManifest, now)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QueryHouseholdOfProfile(connection, transaction, ownerId)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QueryHouseholdOfProfile(connection, transaction, actorProfileId)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QuerySharedSourceId(connection, transaction, sharedLibraryId, sourceKey)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.InsertSharedSource(connection, transaction, sourceId.Value, sharedLibraryId, sourceKey, preview.DestinationKind == \"timeline\" ? \"Timeline\" : SanitizeFolderName(folderName),")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QuerySharedItemOfOrigin(connection, transaction, itemId)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QueryContributor(connection, transaction, contributionItem)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.CopyItemToShared(connection, transaction, sharedItemId, sharedLibraryId, itemId, addedBy, now)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.InsertSharedFileSource(connection, transaction, file.FileId, sharedLibraryId, sourceId, file.Destination, file.ModifiedAt, now)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.InsertSharedAsset(connection, transaction, itemId, sharedItemId, item.OwnerProfileId, preview.DestinationKind, preview.DestinationKind == \"folder\" ? SanitizeFolderName(folderName) : null, actorProfileId, now)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.UpdatePublishedTransfer(connection, transaction, itemId, preview.Operation == \"move\" ? \"cleanup_pending\" : \"completed\", destinationManifest, now, preview.Operation == \"move\" ? (DateTimeOffset?)null : now)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.DeleteFileSource(connection, transaction, file.FileId, item.LibraryId, file.Source)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.UpdateCleanupTransfer(connection, transaction, item.Id, cleanupPending ? \"cleanup_pending\" : \"completed\", manifest, cleanupPending ? refusal is null ? \"The Shared copy is safe, but one or more personal originals still need cleanup.\" : OriginalNotRemovedMessage + refusal : null, now, cleanupPending)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QuerySourceOfFilePath(connection, item.LibraryId, path, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QueryTransferFiles(connection, itemId, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QueryExistingTransfer(connection, itemId, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QueryHouseholdOfProfile(connection, owner, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.QueryServerHousehold(connection, ct)")]
    [InlineData("ViewSharedTransferService.cs", "ViewSharedTransferStoreRepository.UpdateTransferState(connection, transaction, itemId, state, error, DateTimeOffset.UtcNow)")]
    public void TheViewShells_HandTheMovedQueriesTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "View", file));

        Assert.Contains(call, Squash(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ViewOtherPeopleService.cs")]
    [InlineData("ViewPersistenceAdapters.cs")]
    [InlineData("ViewSharedContributionService.cs")]
    [InlineData("ViewSharedTransferService.cs")]
    public void TheViewShells_HoldNoQueryText_AndDoNotUseDapperDirectly(string file)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "View", file));

        Assert.DoesNotContain("using Dapper;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandDefinition", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(SELECT|INSERT|UPDATE|DELETE)\b[^\n]*\b(FROM|INTO|SET)\b", source);
    }

    // The shell's call is split over lines; the pin compares it with the whitespace squeezed out around brackets and commas.
    private static string Squash(string source) =>
        Regex.Replace(Regex.Replace(Regex.Replace(source, @"\s+", " "), @"\(\s+", "("), @"\s+\)", ")");

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
