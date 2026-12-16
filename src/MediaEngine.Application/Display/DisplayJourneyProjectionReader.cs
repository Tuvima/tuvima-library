using MediaEngine.Application.Playback;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;

namespace MediaEngine.Application.Display;

public sealed class DisplayJourneyProjectionReader
{
    private readonly IDatabaseConnection _db;

    public DisplayJourneyProjectionReader(IDatabaseConnection db)
    {
        _db = db;
    }

    public Task<IReadOnlyList<DisplayJourneyRow>> LoadAsync(Guid? profileId, string? lane, CancellationToken ct, bool includeCompleted = false)
    {
        ct.ThrowIfCancellationRequested();
        if (profileId is null || profileId == Guid.Empty)
        {
            return Task.FromResult<IReadOnlyList<DisplayJourneyRow>>([]);
        }
        using var conn = _db.CreateConnection();
        var rows = DisplayJourneyReadRepository.QueryJourneyRows(conn, profileId.Value, includeCompleted, (row, savedTiming) =>
        {
            (row.PositionSeconds, row.DurationSeconds) = SavedPlaybackTiming.Read(savedTiming);
            return row;
        });
        var hiddenLogos = MediaEngine.Storage.Artwork.ArtworkAssetRepository.HiddenLogos(conn);
        foreach (var row in rows)
        {
            row.CoverUrl = DisplayArtworkUrlResolver.Resolve(row.CoverUrl, row.AssetId, "cover", row.CoverState);
            row.SquareUrl = DisplayArtworkUrlResolver.Resolve(row.SquareUrl, row.AssetId, "square", row.SquareState);
            row.BannerUrl = DisplayArtworkUrlResolver.Resolve(row.BannerUrl, row.AssetId, "banner", row.BannerState);
            row.BackgroundUrl = DisplayArtworkUrlResolver.Resolve(row.BackgroundUrl, row.AssetId, "background", row.BackgroundState);
            row.LogoUrl = hiddenLogos.Contains(row.AssetId) || hiddenLogos.Contains(row.WorkId) || hiddenLogos.Contains(row.RootWorkId)
                ? null : DisplayArtworkUrlResolver.Resolve(row.LogoUrl, row.AssetId, "logo", row.LogoState);
        }

        return Task.FromResult<IReadOnlyList<DisplayJourneyRow>>((DisplayMediaRules.NormalizeLane(lane) switch
        {
            "watch" => rows.Where(row => DisplayMediaRules.IsWatchKind(row.MediaType)),
            "read" => rows.Where(row => DisplayMediaRules.IsReadKind(row.MediaType)),
            "listen" => rows.Where(row => DisplayMediaRules.IsListenKind(row.MediaType)),
            _ => rows,
        }).ToList());
    }
}
