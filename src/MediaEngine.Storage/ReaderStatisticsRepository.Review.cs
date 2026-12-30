using System.Globalization;
using Dapper;
using MediaEngine.Contracts.Activity;

namespace MediaEngine.Storage;

public sealed partial class ReaderStatisticsRepository
{
    public Task<bool> SaveReviewOptionsAsync(Guid profile, ReviewOptions options, CancellationToken ct) =>
        _db.ExecuteWriteAsync((db, tx, _) => db.Execute("""
            INSERT INTO profile_review_options(profile_id,enabled,day_goal,title_goal)
            VALUES(@profile,@Enabled,@DayGoal,@TitleGoal)
            ON CONFLICT(profile_id) DO UPDATE SET enabled=excluded.enabled,day_goal=excluded.day_goal,title_goal=excluded.title_goal
            """, new { profile, options.Enabled, options.DayGoal, options.TitleGoal }, tx) == 1, ct);

    public Task<bool> SaveCopyAsync(Guid profile, ManualCopy copy, DateTimeOffset now, CancellationToken ct) =>
        _db.ExecuteWriteAsync((db, tx, _) =>
        {
            var args = new
            {
                profile,
                copy.Id,
                copy.WorkId,
                label = copy.Label.Trim(),
                copy.Unit,
                copy.Position,
                copy.Total,
                copy.Finished,
                copy.Revision,
                stamp = now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                day = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            };
            var changed = db.Execute(copy.Revision == 0 ? """
                INSERT INTO manual_copy_progress(id,profile_id,work_id,label,unit,position,total,finished,revision,updated_at)
                VALUES(@Id,@profile,@WorkId,@label,@Unit,@Position,@Total,@Finished,1,@stamp)
                ON CONFLICT DO NOTHING
                """ : """
                UPDATE manual_copy_progress SET unit=@Unit,position=@Position,total=@Total,finished=@Finished,
                    revision=revision+1,updated_at=@stamp
                WHERE id=@Id AND work_id=@WorkId AND profile_id=@profile AND label=@label AND revision=@Revision
                """, args, tx);
            if (changed != 1)
            {
                return false;
            }

            db.Execute("""
                INSERT INTO manual_activity_days(profile_id,work_id,day,finished)
                SELECT @profile,@WorkId,@day,@Finished WHERE EXISTS
                    (SELECT 1 FROM profile_review_options WHERE profile_id=@profile AND enabled=1)
                ON CONFLICT(profile_id,work_id,day) DO UPDATE SET finished=MAX(finished,excluded.finished)
                """, args, tx);
            return true;
        }, ct);

    private sealed class CopyRow
    {
        public Guid Id { get; init; }
        public Guid WorkId { get; init; }
        public string Label { get; init; } = "";
        public string Unit { get; init; } = "";
        public int Position { get; init; }
        public int? Total { get; init; }
        public bool Finished { get; init; }
        public long Revision { get; init; }
    }

    private sealed record Entry(Guid WorkId, DateOnly Date, bool Finished, long Seconds);

    public PersonalReview Review(Guid profile, int year, ReviewTitle[] titles, IReadOnlyDictionary<Guid, Guid> assets,
        TimeZoneInfo zone, CancellationToken ct)
    {
        using var db = _db.CreateConnection();
        using var tx = db.BeginTransaction(deferred: true);
        var options = db.QuerySingleOrDefault<(bool Enabled, int Days, int Titles)>("""
            SELECT enabled,day_goal,title_goal FROM profile_review_options WHERE profile_id=@profile
            """, new { profile }, tx);
        var settings = new ReviewOptions(options.Enabled, options.Days, options.Titles);
        var allowed = titles.ToDictionary(title => title.WorkId);
        var args = new { profile, user = profile.ToString("D"), assets = GuidSql.ToJsonHexArray(assets.Keys), year = year.ToString("D4") };
        var copies = db.Query<CopyRow>("""
            SELECT id Id,work_id WorkId,label Label,unit Unit,position Position,total Total,finished Finished,revision Revision
            FROM manual_copy_progress WHERE profile_id=@profile ORDER BY updated_at DESC
            """, args, tx).Where(row => allowed.ContainsKey(row.WorkId)).Select(row =>
                new ManualCopy(row.Id, row.WorkId, row.Label, row.Unit, row.Position, row.Total, row.Finished, row.Revision)).ToArray();
        if (!settings.Enabled)
        {
            return new(titles, copies, settings, null);
        }

        var entries = new List<Entry>();
        using var grid = db.QueryMultiple(new CommandDefinition("""
            WITH visible AS MATERIALIZED (SELECT unhex(value) AS id FROM json_each(@assets))
            SELECT asset_id,started_at,finished,played_seconds FROM personal_activity
                WHERE profile_id=@profile AND kind IN ('read','watch','listen') AND asset_id IN (SELECT id FROM visible)
            UNION ALL
            SELECT asset_id,updated_at,progress_pct>=99.5,0 FROM consumption_history
                WHERE profile_id=@profile AND asset_id IN (SELECT id FROM visible);
            SELECT work_id,day,finished FROM manual_activity_days WHERE profile_id=@profile AND substr(day,1,4)=@year;
            SELECT COALESCE(SUM(words_read),0),COALESCE(SUM(total_reading_time_secs),0)
                FROM reader_statistics WHERE user_id=@user AND asset_id IN (SELECT unhex(value) FROM json_each(@assets));
            """, args, tx, cancellationToken: ct));
        foreach (var (asset, stamp, finished, seconds) in grid.Read<(Guid, string, bool, long)>())
        {
            ct.ThrowIfCancellationRequested();
            if (assets.TryGetValue(asset, out var work) && allowed.ContainsKey(work) &&
                DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var utc))
            {
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, zone).DateTime);
                if (day.Year == year)
                {
                    entries.Add(new(work, day, finished, Math.Max(0, seconds)));
                }
            }
        }
        foreach (var (work, stamp, finished) in grid.Read<(Guid, string, bool)>())
        {
            if (allowed.ContainsKey(work) && DateOnly.TryParseExact(stamp, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day))
            {
                entries.Add(new(work, day, finished, 0));
            }
        }
        var (words, reading) = grid.ReadSingle<(long, long)>();
        static int Count(IEnumerable<Entry> rows, bool complete = false) =>
            rows.Where(row => !complete || row.Finished).DistinctBy(row => row.WorkId).Count();
        var days = entries.GroupBy(row => row.Date).OrderBy(g => g.Key)
            .Select(g => new ReviewDay(g.Key, Count(g), Count(g, true), g.Sum(row => row.Seconds))).ToArray();
        var formats = entries.GroupBy(row => allowed[row.WorkId].Format).OrderBy(g => g.Key)
            .Select(g => new ReviewFormat(g.Key, Count(g), Count(g, true), g.Sum(row => row.Seconds))).ToArray();
        return new(titles, copies, settings, new(year, days, formats, Count(entries), Count(entries, true),
            entries.Sum(row => row.Seconds), words, reading));
    }
}
