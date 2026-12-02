using System.Globalization;
using System.Text.Json;
using MediaEngine.Contracts.SmallExtras;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.SmallExtras;

/// <summary>When the newest titles a person may see were added, newest first. A seam so the digest can be tested without the whole catalogue.</summary>
internal interface IRecentAdditionsSource
{
    Task<IReadOnlyList<DateTimeOffset>> LoadNewestAddedAtAsync(Guid profileId, int take, CancellationToken ct);
}

/// <summary>The counts stored with a digest. Counts only: no title, file name or picture of anything the person watched.</summary>
internal sealed record WeeklyDigestPayload(
    int WatchedTitles, int WatchedMinutes,
    int ListenedItems, int ListenedMinutes,
    int ReadTitles, int ReadMinutes,
    int FinishedTitles,
    int AddedTitles, bool AddedCapped);

/// <summary>
/// Weekly digests (spec small-extras D4): a short summary of the week for each person who turned it on, built from local data only (their own
/// activity record and the recent additions they may see) once per week at the configured day and hour. A row per person per week is the durable
/// job record, so a restart or a second check never builds a week twice. Nothing leaves the computer.
/// </summary>
internal sealed class WeeklyDigestService(
    IWeeklyDigestRepository digests,
    IProfileExtrasRepository extras,
    IRecentAdditionsSource recentAdditions,
    SmallExtrasConfigurationProvider configuration,
    TimeProvider clock,
    ILogger<WeeklyDigestService> logger)
{
    /// <summary>How many recent additions are read to count a week's; a week with more says "or more".</summary>
    internal const int AddedLimit = 200;

    private static readonly JsonSerializerOptions Json = MediaEngineJson.Web;

    /// <summary>The week a digest built right now covers: seven days ending the day before the most recent digest moment.</summary>
    internal (DateOnly FirstDay, DateTimeOffset From, DateTimeOffset To, DateTimeOffset Moment) CurrentWeek()
    {
        var settings = configuration.Current.WeeklyDigest;
        SmallExtrasConfigurationProvider.TryParseDay(settings.Day, out var day);
        var zone = clock.LocalTimeZone;
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone);
        var anchorDate = DateOnly.FromDateTime(local.Date).AddDays(-(((int)local.DayOfWeek - (int)day + 7) % 7));
        var moment = At(anchorDate, settings.Hour, zone);
        if (local < moment)
        {
            anchorDate = anchorDate.AddDays(-7);
            moment = At(anchorDate, settings.Hour, zone);
        }

        var first = anchorDate.AddDays(-7);
        return (first, At(first, 0, zone), At(anchorDate, 0, zone), moment);
    }

    /// <summary>Builds this week's digest for every person who has the digest on and has none yet. Returns how many were built.</summary>
    public async Task<int> GenerateDueAsync(CancellationToken ct)
    {
        var week = CurrentWeek();
        var weekStart = week.FirstDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var built = 0;
        foreach (var (profileId, enabledAt) in await extras.ListDigestProfilesAsync(ct).ConfigureAwait(false))
        {
            // A person who turned the digest on after this week's moment waits for the next one.
            if (enabledAt > week.Moment || await digests.ExistsAsync(profileId, weekStart, ct).ConfigureAwait(false))
            {
                continue;
            }

            try
            {
                var payload = await BuildAsync(profileId, week.From, week.To, ct).ConfigureAwait(false);
                if (await digests.AddAsync(profileId, weekStart, clock.GetUtcNow(), JsonSerializer.Serialize(payload, Json), ct).ConfigureAwait(false))
                {
                    built++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One person's digest failing never stops the others; it is tried again at the next check.
                logger.LogWarning(ex, "The weekly digest for profile {ProfileId} could not be built.", profileId);
            }
        }

        await digests.DeleteGeneratedBeforeAsync(
            clock.GetUtcNow().AddDays(-configuration.Current.WeeklyDigest.KeepDays), ct).ConfigureAwait(false);
        return built;
    }

    /// <summary>The digests this profile may show on Home now (their own and any Kids digest sent to them), newest first.</summary>
    public async Task<WeeklyDigestListResponse> ListAsync(Guid viewerProfileId, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-configuration.Current.WeeklyDigest.CardVisibleDays);
        var result = new WeeklyDigestListResponse();
        foreach (var stored in await digests.ListForViewerAsync(viewerProfileId, since, ct).ConfigureAwait(false))
        {
            var payload = Parse(stored.PayloadJson);
            if (payload is null || !DateOnly.TryParseExact(stored.WeekStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first))
            {
                continue;
            }

            result.Digests.Add(new WeeklyDigestDto
            {
                Id = stored.Id,
                ProfileId = stored.ProfileId,
                ProfileName = stored.ProfileName,
                IsOwn = stored.ProfileId == viewerProfileId,
                WeekStart = stored.WeekStart,
                WeekEnd = first.AddDays(6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                WatchedTitles = payload.WatchedTitles,
                WatchedMinutes = payload.WatchedMinutes,
                ListenedItems = payload.ListenedItems,
                ListenedMinutes = payload.ListenedMinutes,
                ReadTitles = payload.ReadTitles,
                ReadMinutes = payload.ReadMinutes,
                FinishedTitles = payload.FinishedTitles,
                AddedTitles = payload.AddedTitles,
                AddedCapped = payload.AddedCapped,
                GeneratedAt = stored.GeneratedAt,
            });
        }

        return result;
    }

    /// <summary>Closes a digest card for this viewer. False when it is not one they may see.</summary>
    public Task<bool> DismissAsync(Guid digestId, Guid viewerProfileId, CancellationToken ct) =>
        digests.DismissAsync(digestId, viewerProfileId, clock.GetUtcNow(), ct);

    private async Task<WeeklyDigestPayload> BuildAsync(Guid profileId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var activity = await digests.GetActivityAsync(profileId, from, to, ct).ConfigureAwait(false);

        // What the person may see that arrived during the week: the same list Home's Recently added reads, for this profile, so hidden
        // libraries, Kids levels and the Vault are already applied.
        var recent = await recentAdditions.LoadNewestAddedAtAsync(profileId, AddedLimit, ct).ConfigureAwait(false);
        var added = recent.Count(addedAt => addedAt >= from && addedAt < to);
        var capped = recent.Count >= AddedLimit && recent[^1] >= from;
        return new WeeklyDigestPayload(
            activity.WatchedTitles, Minutes(activity.WatchedSeconds),
            activity.ListenedItems, Minutes(activity.ListenedSeconds),
            activity.ReadTitles, Minutes(activity.ReadSeconds),
            activity.FinishedTitles, added, capped);
    }

    private static int Minutes(long seconds) => (int)Math.Min(int.MaxValue, seconds / 60);

    private static DateTimeOffset At(DateOnly date, int hour, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(new TimeOnly(hour, 0));
        // A moment that does not exist (a clock change) moves forward to the first one that does.
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private WeeklyDigestPayload? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<WeeklyDigestPayload>(json, Json);
        }
        catch (JsonException ex)
        {
            // A damaged row is skipped; the next week builds a fresh one.
            logger.LogWarning(ex, "A stored weekly digest could not be read.");
            return null;
        }
    }
}

/// <summary>
/// Builds the weekly digests once the day and hour have come, and tidies up expired household messages. Checks every fifteen minutes;
/// the digest rows in the data store make each week happen once, so a restart or an extra check changes nothing.
/// </summary>
internal sealed class WeeklyDigestHostedService(
    IServiceScopeFactory scopes,
    IHouseholdMessageRepository messages,
    TimeProvider clock,
    ILogger<WeeklyDigestHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var built = await scope.ServiceProvider.GetRequiredService<WeeklyDigestService>().GenerateDueAsync(stoppingToken).ConfigureAwait(false);
                    if (built > 0)
                    {
                        logger.LogInformation("Built {Count} weekly digest(s).", built);
                    }

                    await messages.DeleteExpiredAsync(clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "The weekly digest check failed; it will run again at the next check.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }
}
