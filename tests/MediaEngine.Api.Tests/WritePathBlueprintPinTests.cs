using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the query text that moved from five loose services at the top of <c>src/MediaEngine.Api/Services</c> into the blueprints in
/// <c>src/MediaEngine.Storage/Artwork</c>, <c>Enrichment</c>, <c>Pipeline</c> and <c>Upkeep</c>, and that they all still write the
/// way they did: the arguments each shell hands every blueprint call, the connections each opens, the transactions they begin (every
/// one is still begun by the shell's own <c>ExecuteWriteAsync</c> or write lock, never by a blueprint), the order the writes run in
/// and the cancellation points between them. The rows each path stores and deletes are pinned by
/// <c>ServicesWritePathCharacterizationTests</c> and <c>ArtworkWritePathCharacterizationTests</c>.
/// </summary>
public sealed class WritePathBlueprintPinTests
{
    private static readonly string[] Shells =
    [
        "../../MediaEngine.Application/Artwork/ArtworkAssetService.cs",
        "../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs",
        "../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs",
        "../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs",
        "../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs",
    ];

    private static readonly string[] Blueprints =
    [
        "Artwork/ArtworkAssetRepository.cs",
        "Artwork/ArtworkWritebackRepository.cs",
        "Enrichment/EnrichmentRefreshScheduleRepository.cs",
        "Pipeline/RejectedFileCleanupRepository.cs",
        "Upkeep/StorageMaintenanceRepository.cs",
    ];

    [Theory]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryBrowse(connection, query, new ArtworkBrowseFilter(search, normalizedRoles, aspects, mediaTypes, providers, years, entityTypes, targetRole, targetSourceAssetType, boundedOffset, boundedLimit))")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryEntityVariants(connection, entityId, entityType)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryWorkAncestorIds(connection, workId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.InsertAsset(connection, transaction, new NewArtworkAsset(assetId, hash, originalPath,")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.ClearPreferredLinks(connection, transaction, entityId, entityType, role, context, DateTimeOffset.UtcNow.ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.UpsertLink(connection, transaction, BuildLinkWrite(linkId, entityId, entityType, role, context, request))")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryLinkId(connection, transaction, entityId, entityType, request.ArtworkAssetId, role, context)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryLinkIsPreferred(connection, transaction, durableLinkId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.ClearPreferredMirrors(connection, transaction, entityId, entityType, legacyType, DateTimeOffset.UtcNow.ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.UpsertMirror(connection, transaction, durableLinkId, entityId, entityType, legacyType, request.ArtworkAssetId, context, durablePreferred ? 1 : 0, DateTimeOffset.UtcNow.ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryStoredOriginalPath(connection, transaction, request.ArtworkAssetId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.SetCollectionArtwork(connection, transaction, role, stored.OriginalPath, mimeType, entityId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryLink(connection, transaction, linkId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.DeleteLink(connection, transaction, linkId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.DeleteUserMirror(connection, transaction, linkId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.DeleteOrphanedContext(connection, transaction, removed)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.ClearCollectionArtwork(connection, transaction, removed.Role, removed.EntityId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.ClearChosen(connection, transaction, entityId, entityType, role, now)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.ClearCollectionArtwork(connection, transaction, role, entityId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.AssetExists(connection, assetId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.AssetBelongsToEntity(connection, assetId, entityId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryLinkedEntityType(connection, entityId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryChosen(connection, entityType, entityId, role)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryLinkContext(connection, entityType, entityId, role, assetId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryContentPaths(connection, assetId)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", "ArtworkAssetRepository.QueryAssetByHash(connection, hash)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs", "ArtworkWritebackRepository.QueryMusicAssetIdsAfter(connection, _sweepCursor, Math.Clamp(limit, 1, 100), ct)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs", "ArtworkWritebackRepository.UpsertState(connection, transaction, status.MediaAssetId, status.DesiredArtworkAssetId, status.DesiredVersion, state == \"embedded\" ? status.DesiredArtworkAssetId : null, state, incrementAttempt ? 1 : 0, incrementAttempt ? 1 : 0, error, fileModifiedUtc, fileSizeBytes, DateTimeOffset.UtcNow.ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs", "ArtworkWritebackRepository.QueryAsset(connection, id)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs", "ArtworkWritebackRepository.QueryState(connection, id)")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs", "ArtworkWritebackRepository.QueryArtworkPaths(connection, id)")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryScheduleRows(conn, string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim(), string.IsNullOrWhiteSpace(status) ? null : status.Trim(), Math.Clamp(limit, 1, 1000))")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryScheduleSummary(conn, string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim(), string.IsNullOrWhiteSpace(status) ? null : status.Trim(), now.ToString(\"O\"), now.AddDays(7).ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryScheduleForEntity(conn, normalizedType, entityId)")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryWorkTarget(conn, entityId)")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryPeopleToSeed(conn, tx)")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryWorksToSeed(conn, tx, now.ToString(\"O\"), CapabilityId.EnrichmentStructuredDiscoveryMetadata, StructuredDiscoveryFieldCatalog.CapabilityVersion, structuredPolicy)")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.ReleaseStaleQueuedRows(conn, tx, now.ToString(\"O\"), now.AddHours(-24).ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryPersonSeed(conn, tx, entityId)")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.QueryWorkSeed(conn, tx, entityId, now.ToString(\"O\"), CapabilityId.EnrichmentStructuredDiscoveryMetadata, StructuredDiscoveryFieldCatalog.CapabilityVersion)")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.UpsertSeed(conn, tx, entityType, seed.EntityId, stage, provider, policy, intervalDays, lastSuccess?.ToString(\"O\"), nextDue.ToString(\"O\"), now.ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", "EnrichmentRefreshScheduleRepository.MarkQueued(conn, tx, entityType, entityId, operationId, reason, now.ToString(\"O\"))")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", "RejectedFileCleanupRepository.QueryExpiredRejectedAssets(conn, cutoff)")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", "RejectedFileCleanupRepository.DeleteReviewQueueEntries(conn, assetId)")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", "RejectedFileCleanupRepository.DeleteAsset(conn, assetId)")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", "RejectedFileCleanupRepository.DeleteEmptyEditions(conn, workId.Value)")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", "RejectedFileCleanupRepository.ClearRejection(conn, workId.Value)")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", "RejectedFileCleanupRepository.DeleteWorkWithoutEditions(conn, workId.Value)")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", "RejectedFileCleanupRepository.DeleteCollectionWithoutWorks(conn, collectionId.Value)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.CountExpiredProviderResponses(conn, now)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.DeleteExpiredProviderResponses(conn, now)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.CountStaleSearchResults(conn, searchCutoff)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.DeleteStaleSearchResults(conn, searchCutoff)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.QueryExpiredImageCacheRows(conn, cutoff)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.DeleteImageCacheRow(conn, row.ContentHash)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.CountDuplicateClaims(conn, limit)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.DeleteDuplicateClaims(conn, limit)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.CountUiSettingsCacheRows(conn)")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", "StorageMaintenanceRepository.QueryReferencedImagePaths(conn)")]
    public void TheWriteShells_HandTheMovedQueriesTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        Assert.Contains(call, Squash(ReadShell(file)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs")]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs")]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs")]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs")]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs")]
    public void TheWriteShells_HoldNoQueryText_AndDoNotUseDapperDirectly(string file)
    {
        var source = ReadShell(file);

        Assert.DoesNotContain("using Dapper;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandDefinition", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateCommand", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(SELECT|INSERT|UPDATE|DELETE)\b[^\n]*\b(FROM|INTO|SET)\b", source);
    }

    [Theory]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs", 10, 4)]
    [InlineData("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs", 4, 1)]
    [InlineData("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs", 3, 3)]
    [InlineData("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs", 7, 0)]
    [InlineData("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs", 4, 0)]
    public void TheWriteShells_OpenTheSameConnectionsAndBeginTheSameTransactionsAsBeforeTheMove(string file, int connections, int writeQueueCalls)
    {
        var source = ReadShell(file);

        Assert.Equal(connections, Regex.Matches(source, @"\.CreateConnection\(\)").Count);
        Assert.Equal(writeQueueCalls, Regex.Matches(source, @"\bExecuteWriteAsync\(").Count);
        Assert.DoesNotContain("BeginTransaction", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStorageMaintenanceRun_StillHoldsTheWriteLockAroundTheCountsAndPurges_AndRebuildsTheCacheAfterReleasingIt()
    {
        var source = Squash(ReadShell("../../MediaEngine.Application/Upkeep/StorageMaintenanceService.cs"));

        AssertInOrder(
            source,
            "await _db.AcquireWriteLockAsync(ct).ConfigureAwait(false); try {",
            "PurgeExpiredCache(\"Provider response cache\"",
            "PurgeExpiredCache(\"Search result cache\"",
            "steps.Add(CleanImageCache(",
            "steps.Add(CompactDuplicateClaims(",
            "} finally { _db.ReleaseWriteLock(); }",
            "steps.Add(await RebuildUiSettingsCacheAsync(request.DryRun, ct).ConfigureAwait(false));");
        Assert.Contains("if (!dryRun && expired > 0) { delete(conn); }", source, StringComparison.Ordinal);
        Assert.Contains("if (!dryRun && count > 0) { StorageMaintenanceRepository.DeleteDuplicateClaims(conn, limit); }", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRejectedFileCleanup_StillRunsEachDeleteOnItsOwnConnectionInTheSameOrder_AfterTheFileIsDeleted_AndBeforeTheLog()
    {
        var source = Squash(ReadShell("../../MediaEngine.Application/Pipeline/RejectedFileCleanupService.cs"));

        AssertInOrder(
            source,
            "RejectedFileCleanupRepository.QueryExpiredRejectedAssets(conn, cutoff)",
            "ct.ThrowIfCancellationRequested();",
            "File.Delete(filePath);",
            "using (var conn = _db.CreateConnection()) { RejectedFileCleanupRepository.DeleteReviewQueueEntries(conn, assetId); }",
            "using (var conn = _db.CreateConnection()) { RejectedFileCleanupRepository.DeleteAsset(conn, assetId); }",
            "using var conn = _db.CreateConnection(); RejectedFileCleanupRepository.DeleteEmptyEditions(conn, workId.Value);",
            "using var conn = _db.CreateConnection(); RejectedFileCleanupRepository.ClearRejection(conn, workId.Value);",
            "using var conn = _db.CreateConnection(); RejectedFileCleanupRepository.DeleteWorkWithoutEditions(conn, workId.Value);",
            "using var conn = _db.CreateConnection(); RejectedFileCleanupRepository.DeleteCollectionWithoutWorks(conn, collectionId.Value);",
            "await _activityRepo.LogAsync(",
            "await _collections.DeleteEmptyCuratedCollectionsAsync(ct);");
    }

    [Fact]
    public void TheEnrichmentCalendar_StillSeedsAndReleasesInsideOneWriteQueueTransaction_InTheSameOrder()
    {
        var source = Squash(ReadShell("../../MediaEngine.Application/Enrichment/EnrichmentRefreshScheduleService.cs"));

        AssertInOrder(
            source,
            "private Task SynchronizeAsync(CancellationToken ct)",
            "return _db.ExecuteWriteAsync((conn, tx, innerCt) => { innerCt.ThrowIfCancellationRequested();",
            "var people = EnrichmentRefreshScheduleRepository.QueryPeopleToSeed(conn, tx);",
            "UpsertSeed(conn, tx, \"Person\", person,",
            "var works = EnrichmentRefreshScheduleRepository.QueryWorksToSeed(",
            "UpsertSeed(conn, tx, \"Work\", work,",
            "EnrichmentRefreshScheduleRepository.ReleaseStaleQueuedRows(",
            "}, ct); }",
            "private Task EnsureEntityScheduledAsync(",
            "return _db.ExecuteWriteAsync((conn, tx, innerCt) => { innerCt.ThrowIfCancellationRequested();",
            "EnrichmentRefreshScheduleRepository.QueryPersonSeed(conn, tx, entityId)",
            "EnrichmentRefreshScheduleRepository.QueryWorkSeed(");
        AssertInOrder(
            source,
            "await EnsureEntityScheduledAsync(normalizedType, entityId, ct).ConfigureAwait(false); var now = DateTimeOffset.UtcNow;",
            "await MarkQueuedAsync(normalizedType, entityId, operationId, reason, now, ct).ConfigureAwait(false); await _activity.LogAsync(");
        Assert.Contains("=> _db.ExecuteWriteAsync((conn, tx, innerCt) => EnrichmentRefreshScheduleRepository.MarkQueued(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheArtworkLibrary_StillRunsEachWriteInsideTheWriteQueueTransaction_InTheSameOrderAndWithTheSameBranches()
    {
        var source = Squash(ReadShell("../../MediaEngine.Application/Artwork/ArtworkAssetService.cs"));

        AssertInOrder(
            source,
            "await database.ExecuteWriteAsync((connection, transaction, token) => { token.ThrowIfCancellationRequested(); ArtworkAssetRepository.InsertAsset(",
            "return true; }, ct);",
            "public Task LinkAsync(",
            "database.ExecuteWriteAsync((connection, transaction, token) => { token.ThrowIfCancellationRequested(); if (string.Equals(entityType, \"Edition\"",
            "if (request.Preferred) { ArtworkAssetRepository.ClearPreferredLinks(",
            "var linkId = Guid.NewGuid(); ArtworkAssetRepository.UpsertLink(",
            "var durableLinkId = ArtworkAssetRepository.QueryLinkId(",
            "var durablePreferred = ArtworkAssetRepository.QueryLinkIsPreferred(",
            "if (durablePreferred && entityType is \"Work\" or \"Person\" or \"Universe\" or \"FictionalEntity\") {",
            "if (request.Preferred) { ArtworkAssetRepository.ClearPreferredMirrors(",
            "} ArtworkAssetRepository.UpsertMirror(",
            "if (request.Preferred && string.Equals(entityType, \"Collection\", StringComparison.OrdinalIgnoreCase)) {",
            "ArtworkAssetRepository.QueryStoredOriginalPath(",
            "ArtworkAssetRepository.SetCollectionArtwork(",
            "public Task RemoveLinkAsync(",
            "var removed = ArtworkAssetRepository.QueryLink(",
            "ArtworkAssetRepository.DeleteLink(",
            "ArtworkAssetRepository.DeleteUserMirror(",
            "if (removed is not null) { ArtworkAssetRepository.DeleteOrphanedContext(",
            "if (removed is { IsPreferred: true } && string.Equals(removed.EntityType, \"Collection\", StringComparison.OrdinalIgnoreCase)) { ArtworkAssetRepository.ClearCollectionArtwork(",
            "public Task ClearChosenAsync(",
            "var now = DateTimeOffset.UtcNow.ToString(\"O\"); ArtworkAssetRepository.ClearChosen(",
            "if (string.Equals(entityType, \"Collection\", StringComparison.OrdinalIgnoreCase)) { ArtworkAssetRepository.ClearCollectionArtwork(");
    }

    [Fact]
    public void TheArtworkWriteback_StillStoresItsStateInsideTheWriteQueueTransaction_AndTheSweepStillChecksItsTokenBeforeReading()
    {
        var shell = Squash(ReadShell("../../MediaEngine.Application/Artwork/ArtworkWritebackService.cs"));
        var blueprint = ReadBlueprint("Artwork/ArtworkWritebackRepository.cs");

        Assert.Contains("await database.ExecuteWriteAsync((connection, transaction, _) => { ArtworkWritebackRepository.UpsertState(connection, transaction,", shell, StringComparison.Ordinal);
        Assert.Contains("ct.ThrowIfCancellationRequested(); return connection.Query<Guid>(", Squash(blueprint), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Artwork/ArtworkAssetRepository.cs")]
    [InlineData("Artwork/ArtworkWritebackRepository.cs")]
    [InlineData("Enrichment/EnrichmentRefreshScheduleRepository.cs")]
    [InlineData("Pipeline/RejectedFileCleanupRepository.cs")]
    [InlineData("Upkeep/StorageMaintenanceRepository.cs")]
    public void TheWriteBlueprints_NeverOpenAConnectionBeginATransactionOrTakeALock(string file)
    {
        var source = ReadBlueprint(file);

        foreach (var forbidden in new[] { "CreateConnection", ".Open(", "BeginTransaction", ".Commit(", ".Rollback(", "ExecuteWriteAsync", "AcquireWriteLock", "ReleaseWriteLock", "TransactionScope" })
        {
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Artwork/ArtworkAssetRepository.cs")]
    [InlineData("Artwork/ArtworkWritebackRepository.cs")]
    [InlineData("Enrichment/EnrichmentRefreshScheduleRepository.cs")]
    public void EveryBlueprintMethodThatTakesATransaction_PassesItToEveryStatementItRuns(string file)
    {
        var source = ReadBlueprint(file);
        var methods = Regex.Split(source, @"(?=^    public static )", RegexOptions.Multiline).Where(chunk => chunk.StartsWith("    public static ", StringComparison.Ordinal)).ToList();
        var withTransaction = methods.Where(chunk => chunk.Contains("IDbTransaction", StringComparison.Ordinal)).ToList();
        var offenders = new List<string>();

        foreach (var method in withTransaction)
        {
            var statements = Regex.Matches(method, @"\b(?:connection|conn)\.(?:Execute|ExecuteScalar|Query|QueryFirstOrDefault|QuerySingle|QuerySingleOrDefault)(?:<[^>]*>)?\(");
            var carried = Regex.Matches(method, @"(?:,\s*|transaction:\s*)(?:transaction|tx)\)");
            if (statements.Count == 0 || carried.Count < statements.Count)
            {
                offenders.Add(Regex.Match(method, @"public static [^\(]+\(").Value);
            }
        }

        Assert.True(withTransaction.Count > 0);
        Assert.True(offenders.Count == 0, "These write blueprints run a statement without the caller's transaction: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("Artwork/ArtworkAssetRepository.cs", "transaction")]
    [InlineData("Enrichment/EnrichmentRefreshScheduleRepository.cs", "tx")]
    public void TheReadsTheShellRunsOutsideATransaction_TakeNone(string file, string name)
    {
        var source = ReadBlueprint(file);
        var methods = Regex.Split(source, @"(?=^    public static )", RegexOptions.Multiline).Where(chunk => chunk.StartsWith("    public static ", StringComparison.Ordinal));

        foreach (var method in methods.Where(chunk => !chunk.Contains("IDbTransaction", StringComparison.Ordinal)))
        {
            Assert.DoesNotMatch($@"\b{name}\b", method);
        }
    }

    private static void AssertInOrder(string source, params string[] fragments)
    {
        var from = 0;
        foreach (var fragment in fragments)
        {
            var at = source.IndexOf(fragment, from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"Expected '{fragment}' after position {from}.");
            from = at + fragment.Length;
        }
    }

    // The shell's call is split over lines; the pin compares it with the whitespace squeezed out around brackets and commas.
    private static string Squash(string source) =>
        Regex.Replace(Regex.Replace(Regex.Replace(source, @"\s+", " "), @"\(\s+", "("), @"\s+\)", ")");

    private static string ReadShell(string file) => File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", file));

    private static string ReadBlueprint(string file) => File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Storage", file));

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
