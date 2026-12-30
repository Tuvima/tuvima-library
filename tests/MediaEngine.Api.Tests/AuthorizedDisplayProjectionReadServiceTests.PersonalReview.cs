using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Contracts.Activity;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task ManualCopies_StayOutsidePlaybackAndTemporaryLensPositionsAndRespectPrivateStatisticsOptIn()
    {
        var first = Guid.NewGuid();
        var other = Guid.NewGuid();
        await CreateHumanAsync(first, EveryFeature, new HashSet<Guid>());
        await CreateHumanAsync(other, EveryFeature, new HashSet<Guid>());
        var owner = ProfileOf(first);
        var reader = ProfileOf(other);
        var library = Guid.NewGuid();
        var book = await InsertOwnedWorkWithIdAsync(library, "Paper book", "Books");
        var film = await InsertOwnedWorkWithIdAsync(library, "Adaptation", "Movie");
        var repository = new ReaderStatisticsRepository(_database);
        ReviewTitle[] titles = [new(book.WorkId, "Book", "books"), new(film.WorkId, "Film", "movies")];
        var assets = new Dictionary<Guid, Guid> { [book.AssetId] = book.WorkId, [film.AssetId] = film.WorkId };
        PersonalReview Read(Guid profile) => repository.Review(profile, 2027, titles, assets, TimeZoneInfo.Utc, default);
        var now = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var copy = new ManualCopy(Guid.NewGuid(), book.WorkId, "First edition", "Page", 22, 90, false);
        Assert.True(PersonalReviewEndpoints.Valid(new(2027, Save: copy)));
        Assert.False(PersonalReviewEndpoints.Valid(new(2027, Save: copy with { Position = 91 })));
        Assert.False(PersonalReviewEndpoints.Valid(new(2027, Save: copy with { Unit = "Percent", Total = 90 })));
        Assert.True(await repository.SaveCopyAsync(owner, copy, now.AddDays(-1), default));
        Assert.Null(Read(owner).Year);
        Assert.Empty(Read(reader).Copies);
        Assert.True(await repository.SaveReviewOptionsAsync(owner, new(true, 13, 6), default));
        var pending = Assert.Single(Read(owner).Copies);
        Assert.Empty(Read(owner).Year!.Days);
        Assert.Equal(80d, PrivateWorldEndpoints.LivePosition(new()
        {
            ProfileId = owner,
            Devices = [new() { AssetId = film.AssetId, DeviceId = "local", PositionSeconds = 80, DurationSeconds = 100 }]
        }, film.AssetId, new(owner, "local"))?.Percent);
        Assert.Equal(pending, Assert.Single(Read(owner).Copies));
        Assert.False(await repository.SaveCopyAsync(reader, pending, now, default));
        Assert.True(await repository.SaveCopyAsync(owner, pending with { Position = 90, Finished = true }, now, default));
        Assert.False(await repository.SaveCopyAsync(owner, pending, now, default));
        using var connection = _database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM user_states WHERE user_id=@owner AND asset_id IN (@book,@film)",
            new { owner, book = book.AssetId, film = film.AssetId }));
        connection.Execute("""
            INSERT INTO personal_activity(id,profile_id,kind,started_at,played_seconds,finished,asset_id,work_id,media_type,title)
                VALUES(@id,@owner,'watch','2027-01-02T01:00:00Z',130,0,@AssetId,@WorkId,'Movies','Film')
            """, new { id = Guid.NewGuid(), owner, film.AssetId, film.WorkId });
        await repository.UpsertAsync(new ReaderStatistics
        {
            Id = Guid.NewGuid(),
            UserId = owner.ToString("D"),
            AssetId = book.AssetId,
            TotalReadingTimeSecs = 300,
            WordsRead = 500,
        });
        var annual = Read(owner).Year!;
        Assert.Equal(2, annual.Titles);
        Assert.Equal(1, annual.Finished);
        Assert.Equal(2, Assert.Single(annual.Days).Titles);
        Assert.Equal(130, annual.PlayedSeconds);
        Assert.Equal(500, annual.LifetimeWordsRead);
        Assert.Null(Read(reader).Year);
        var hidden = repository.Review(owner, 2027, [], new Dictionary<Guid, Guid>(), TimeZoneInfo.Utc, default);
        Assert.Empty(hidden.Copies);
        Assert.Empty(hidden.Year!.Days);
        Assert.Equal(0, hidden.Year.LifetimeWordsRead);
        Assert.True(await repository.SaveReviewOptionsAsync(owner, new(), default));
        Assert.Null(Read(owner).Year);
        Assert.True(Assert.Single(Read(owner).Copies).Finished);
    }
}
