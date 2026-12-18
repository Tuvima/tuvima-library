using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.View;

/// <summary>What a caller asked of the View lists: the values the list, the timeline index and the "added by" chips read from the request.</summary>
internal sealed record ViewAssetListQuery(
    string? Scope = null,
    Guid? ScopeProfileId = null,
    int Limit = 0,
    string? Cursor = null,
    DateTimeOffset? AnchorBefore = null,
    string? Search = null,
    string[]? Kind = null,
    bool? Favorite = null,
    bool? Hidden = null,
    Guid? GalleryId = null,
    string? Lifecycle = null,
    bool? WithoutLocation = null,
    string? PersonKey = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    Guid[]? Tag = null,
    Guid[]? Correspondent = null,
    Guid[]? DocType = null,
    DateOnly? DocFrom = null,
    DateOnly? DocTo = null,
    string? Filing = null,
    string[]? Field = null,
    string? DocSort = null,
    string? Sort = null,
    Guid[]? AddedBy = null,
    bool? Missing = null,
    Guid[]? Source = null,
    bool AnyTag = false,
    bool CollapseStacks = false,
    string[]? DynamicRanges = null,
    string[]? Ratings = null);

/// <summary>
/// The View lists: the timeline page, "on this day", the timeline index and the "added by" chips. Each checks the caller first, then the
/// default-scope permission, then resolves the scope, then narrows the kinds to those the profile may use before anything is counted or read.
/// </summary>
internal sealed class ViewAssetListingService(
    IViewRequestProfileContext identity,
    IViewProfileRepository preferences,
    IViewResourceAuthorizationService authorization,
    IViewQueryOrchestrator queries,
    IEditorConfigurationSource editorConfig)
{
    public async Task<ViewOutcome<ViewAssetTimelinePageDto>> ListAsync(ViewAssetListQuery query, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (!authority.IsAuthenticated)
        {
            return ViewOutcome.Unauthenticated();
        }

        try
        {
            var preferenceAccess = await ViewAccessChecks.AuthorizeDefaultScopePreferenceAsync(
                authority, query.Scope, authorization, ct);
            if (preferenceAccess is not null)
            {
                return ViewOutcome.Denied(preferenceAccess.Outcome);
            }

            var requested = authority.ActiveProfileId is { } profileId
                ? await ViewAccessChecks.GetScopeAsync(profileId, query.Scope, query.ScopeProfileId, preferences, ct)
                : ViewAccessChecks.ParseScope(query.Scope, query.ScopeProfileId);
            var allowedKinds = await ViewAccessChecks.KindsWithoutBlockedDocumentsAsync(authority, query.Kind, preferences, ct);
            if (allowedKinds is null)
            {
                return ViewRefusals.DocumentsRefused();
            }

            var documentFilter = ViewDocumentFilterBuilder.BuildDocumentFilter(
                query.Tag, query.Correspondent, query.DocType, query.DocFrom, query.DocTo, query.Filing, query.Field, query.DocSort, query.AnyTag);
            // "Recently added" orders by when the item was added, newest first. Its page boundary is the added time plus the item key.
            var byAdded = string.Equals(query.Sort, "added", StringComparison.OrdinalIgnoreCase);
            DateTimeOffset? addedBefore = null;
            string? addedKey = null;
            var newer = query.Cursor?.StartsWith("newer:", StringComparison.Ordinal) == true;
            var position = newer ? query.Cursor![6..] : query.Cursor;
            if (newer && (string.IsNullOrWhiteSpace(position) || !string.IsNullOrWhiteSpace(documentFilter?.Sort)))
            {
                return ViewOutcome.BadRequest("The page position is not valid.");
            }

            if (byAdded && !ViewAddedCursor.TryDecode(position, out addedBefore, out addedKey))
            {
                return ViewOutcome.BadRequest("The page position is not valid.");
            }

            var result = await queries.QueryAsync(new ViewAssetQueryRequest(
                requested, query.Limit, byAdded ? null : position, query.Search, allowedKinds,
                query.Favorite == true, query.Hidden == true, query.Hidden == true, query.GalleryId,
                ViewAccessChecks.ParseLifecycle(query.Lifecycle),
                AllowStaleSelectionFallback: string.IsNullOrWhiteSpace(query.Scope),
                AnchorBefore: query.AnchorBefore, WithoutLocation: query.WithoutLocation == true,
                PersonKey: query.PersonKey, From: query.From, To: query.To, DocumentFilter: documentFilter,
                AddedByProfileIds: query.AddedBy is { Length: > 0 } ? query.AddedBy : null,
                IncludeMissing: query.Missing == true,
                CollapseStacks: query.CollapseStacks, DynamicRanges: query.DynamicRanges, Ratings: query.Ratings,
                SourceIds: query.Source is { Length: > 0 } ? query.Source : null,
                Newer: newer, SortByAddedAt: byAdded, AddedBefore: byAdded ? addedBefore : null, AddedAfterKey: byAdded ? addedKey : null), ct);
            return ViewOutcome.FromAccess(result.Outcome, result.Page is { } timelinePage
                ? timelinePage with
                {
                    Items = ViewItemCapabilities.ForViewer(timelinePage.Items, authority.ActiveProfileId),
                    NextCursor = byAdded && timelinePage.HasMore && timelinePage.Items.Count > 0
                        ? ViewAddedCursor.Encode(timelinePage.Items[^1])
                        : timelinePage.NextCursor,
                    // The View editor's photo list reads a gallery's items; the numbers it follows (config/editor.json) ride on that read.
                    EditorLimits = query.GalleryId is null
                        ? null
                        : new ViewEditorLimitsDto(editorConfig.Current.InlineSupportingFiles, editorConfig.Current.ItemListPageSize),
                }
                : null);
        }
        catch (ArgumentException exception) { return ViewOutcome.BadRequest(exception.Message); }
        catch (InvalidOperationException exception) { return ViewOutcome.Unprocessable(exception.Message); }
    }

    /// <summary>
    /// On this day: photos and videos taken on this month and day in earlier years. The scopes are fixed here, never taken
    /// from the request: only the caller's own space and the Shared Library are read, so no look at another person is logged.
    /// </summary>
    public async Task<ViewOutcome<ViewOnThisDayDto>> OnThisDayAsync(int month, int day, int year, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (!authority.IsAuthenticated)
        {
            return ViewOutcome.Unauthenticated();
        }

        if (month is < 1 or > 12 || day is < 1 or > 31 || year is < 1900 or > 9999)
        {
            return ViewOutcome.BadRequest("The date is not valid.");
        }

        try
        {
            var found = new Dictionary<Guid, LocalAssetDto>();
            foreach (var kind in new[] { ViewScopeKind.Mine, ViewScopeKind.Shared })
            {
                var result = await queries.QueryAsync(new ViewAssetQueryRequest(
                    new ViewScopeRequest(kind), 200, MediaKinds: [LocalAssetMediaKinds.Image, LocalAssetMediaKinds.Video],
                    OnThisDay: new LocalAssetOnThisDay(month, day, year)), ct);
                if (result.Page is { } page)
                {
                    foreach (var item in ViewItemCapabilities.ForViewer(page.Items, authority.ActiveProfileId))
                    {
                        found.TryAdd(item.Id, item);
                    }
                }
            }

            var years = found.Values
                .GroupBy(item => (item.CapturedAt ?? item.CreatedAt).Year)
                .OrderByDescending(group => group.Key)
                .Take(12)
                .Select(group => new ViewOnThisDayYearDto(group.Key, group.Count(),
                    group.OrderBy(item => item.CapturedAt ?? item.CreatedAt).ThenBy(item => item.Id).First()))
                .ToList();
            return new ViewOnThisDayDto(years);
        }
        catch (ArgumentException exception) { return ViewOutcome.BadRequest(exception.Message); }
        catch (InvalidOperationException exception) { return ViewOutcome.Unprocessable(exception.Message); }
    }

    public async Task<ViewOutcome<ViewTimelineIndexDto>> TimelineIndexAsync(ViewAssetListQuery query, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (!authority.IsAuthenticated)
        {
            return ViewOutcome.Unauthenticated();
        }

        try
        {
            var preferenceAccess = await ViewAccessChecks.AuthorizeDefaultScopePreferenceAsync(
                authority, query.Scope, authorization, ct);
            if (preferenceAccess is not null)
            {
                return ViewOutcome.Denied(preferenceAccess.Outcome);
            }

            var requested = authority.ActiveProfileId is { } profileId
                ? await ViewAccessChecks.GetScopeAsync(profileId, query.Scope, query.ScopeProfileId, preferences, ct)
                : ViewAccessChecks.ParseScope(query.Scope, query.ScopeProfileId);
            // The index counts and searches the same rows as the list, so a profile without Documents never
            // gets document-derived counts or document-text matches from it either.
            var allowedKinds = await ViewAccessChecks.KindsWithoutBlockedDocumentsAsync(authority, query.Kind, preferences, ct);
            if (allowedKinds is null)
            {
                return ViewRefusals.DocumentsRefused();
            }

            var result = await queries.IndexAsync(new ViewAssetQueryRequest(
                requested, 120, Search: query.Search, MediaKinds: allowedKinds,
                FavoritesOnly: query.Favorite == true,
                IncludeHidden: query.Hidden == true,
                HiddenOnly: query.Hidden == true,
                GalleryId: query.GalleryId,
                Lifecycle: ViewAccessChecks.ParseLifecycle(query.Lifecycle),
                AllowStaleSelectionFallback: string.IsNullOrWhiteSpace(query.Scope),
                From: query.From, To: query.To, IncludeMissing: query.Missing == true,
                DocumentFilter: ViewDocumentFilterBuilder.BuildDocumentFilter(query.Tag, null, null, null, null, null, null),
                AddedByProfileIds: query.AddedBy is { Length: > 0 } ? query.AddedBy : null,
                CollapseStacks: query.CollapseStacks, DynamicRanges: query.DynamicRanges, Ratings: query.Ratings,
                SourceIds: query.Source is { Length: > 0 } ? query.Source : null), ct);
            return ViewOutcome.FromAccess(result.Outcome, result.Index);
        }
        catch (ArgumentException exception) { return ViewOutcome.BadRequest(exception.Message); }
        catch (InvalidOperationException exception) { return ViewOutcome.Unprocessable(exception.Message); }
    }

    /// <summary>The profiles that added items in a scope, with counts: the chips that filter a shared gallery by who added it.</summary>
    public async Task<ViewOutcome<IReadOnlyList<ViewAddedByDto>>> AddedByAsync(ViewAssetListQuery query, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (!authority.IsAuthenticated)
        {
            return ViewOutcome.Unauthenticated();
        }

        try
        {
            var preferenceAccess = await ViewAccessChecks.AuthorizeDefaultScopePreferenceAsync(
                authority, query.Scope, authorization, ct);
            if (preferenceAccess is not null)
            {
                return ViewOutcome.Denied(preferenceAccess.Outcome);
            }

            var requested = authority.ActiveProfileId is { } profileId
                ? await ViewAccessChecks.GetScopeAsync(profileId, query.Scope, query.ScopeProfileId, preferences, ct)
                : ViewAccessChecks.ParseScope(query.Scope, query.ScopeProfileId);
            // The counts read the same rows the list reads, so a kind the caller may not use never adds to a count.
            var allowedKinds = await ViewAccessChecks.KindsWithoutBlockedDocumentsAsync(authority, query.Kind, preferences, ct);
            if (allowedKinds is null)
            {
                return ViewRefusals.DocumentsRefused();
            }

            var result = await queries.AddedByAsync(new ViewAssetQueryRequest(
                requested, 120, MediaKinds: allowedKinds,
                AllowStaleSelectionFallback: string.IsNullOrWhiteSpace(query.Scope)), ct);
            return ViewOutcome.FromAccess(result.Outcome, result.Profiles);
        }
        catch (ArgumentException exception) { return ViewOutcome.BadRequest(exception.Message); }
        catch (InvalidOperationException exception) { return ViewOutcome.Unprocessable(exception.Message); }
    }
}
