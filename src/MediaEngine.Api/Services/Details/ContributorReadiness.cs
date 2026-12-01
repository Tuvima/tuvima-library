using Dapper;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.Details;

public sealed class ContributorReadiness(IDatabaseConnection database)
{
    public Task ApplyAsync(DetailPageViewModel detail, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var credits = detail.ContributorGroups.Concat(detail.FullContributorGroups)
            .SelectMany(group => group.Credits).Concat(detail.PreviewContributors).ToArray();
        var ids = credits.Select(credit => credit.EntityId).Where(id => Guid.TryParse(id, out _)).Select(Guid.Parse).Distinct().Select(GuidSql.ToBlob).ToArray();
        if (ids.Length == 0)
        {
            return Task.CompletedTask;
        }
        using var connection = database.CreateConnection();
        var pending = DetailContributorReadRepository.QueryPeopleStillUpdating(connection, ids, ct).Select(id => id.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var credit in credits)
        {
            credit.IsUpdatingDetails = pending.Contains(credit.EntityId);
        }
        return Task.CompletedTask;
    }
}
