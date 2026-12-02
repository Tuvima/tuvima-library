using MediaEngine.Api.Security;
using MediaEngine.Application.Reading;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Reading;

namespace MediaEngine.Api.Services.Reading;

/// <summary>
/// Finds the next issue the library owns after a comic, using the Series order the library already keeps (manifest number, the issue's own
/// stored position, then its decimal position). Only owned issues count, a missing issue is skipped, and an issue the profile may not read is skipped too.
/// </summary>
internal sealed class ReaderNextIssueService(
    IDatabaseConnection database,
    CatalogueResourceAuthorizationService authorization,
    IMediaAssetRepository assets,
    IReaderTitleService titles) : IReaderNextIssueService
{
    // A Series has at most a few hundred issues; looking at the next handful of owned ones is enough to get past gaps the profile cannot read.
    private const int CandidateLimit = 10;

    public async Task<ReaderNextIssue?> FindAsync(HttpContext context, Guid assetId, Guid? profileId, CancellationToken ct)
    {
        (Guid WorkId, Guid? CollectionId)? current;
        using (var connection = database.CreateConnection())
        {
            current = ReaderNextIssueReadRepository.QueryOwningWork(connection, assetId, ct);
        }

        if (current is not { CollectionId: { } collectionId })
        {
            return null;
        }

        // Every owned issue of the Series with what the Series order reads: the manifest's number for this Series, the issue's own
        // stored (Series, position) pair, then its decimal position. The same rule the Series page and shelf sort by.
        IReadOnlyList<ReaderNextIssueMember> members;
        using (var connection = database.CreateConnection())
        {
            members = ReaderNextIssueReadRepository.QueryOwnedMembers(connection, collectionId, ct);
        }

        var ordered = SeriesOrdering.Order(
            members.GroupBy(member => member.WorkId).Select(group => group.First()),
            member => SeriesOrdering.BuildInput(
                member.MembershipScope,
                member.ManifestOrdinal,
                member.OrdinalScopeQid,
                member.SeriesQid,
                SeriesPositionPairs.SortValueOf(member.PlacementPosition) ?? member.WorkOrdinalSort,
                member.PublicationDate,
                member.Title));
        var at = ordered.FindIndex(member => member.WorkId == current.Value.WorkId);
        if (at < 0)
        {
            return null;
        }

        // A numbered Series run is the "next" one; supplementary and collected members are not the next issue.
        IReadOnlyList<Guid> candidates = ordered
            .Skip(at + 1)
            .Where(member => !SeriesOrdering.IsAlsoInThisWorld(member.MembershipScope))
            .Take(CandidateLimit)
            .Select(member => member.WorkId)
            .ToList();

        foreach (var workId in candidates)
        {
            var allowed = await authorization.GetAuthorizedAssetIdsForWorkAsync(
                context, workId, profileId, ApplicationPermissionIds.LibraryRead, ct);
            foreach (var candidate in allowed)
            {
                var asset = await assets.FindByIdAsync(candidate, ct);
                if (asset is null || ReaderFormats.ReaderFormatOf(asset.FilePathRoot) != "comic")
                {
                    continue;
                }

                var title = await titles.GetAsync(candidate, isComic: true, ct);
                return new ReaderNextIssue(candidate, workId, collectionId, title.Series, title.Subtitle ?? title.Title);
            }
        }

        return null;
    }
}
