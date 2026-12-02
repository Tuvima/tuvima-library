namespace MediaEngine.Application.SmallExtras;

/// <summary>When the newest titles a person may see were added, newest first. A seam so the digest can be tested without the whole catalogue.</summary>
internal interface IRecentAdditionsSource
{
    Task<IReadOnlyList<DateTimeOffset>> LoadNewestAddedAtAsync(Guid profileId, int take, CancellationToken ct);
}
