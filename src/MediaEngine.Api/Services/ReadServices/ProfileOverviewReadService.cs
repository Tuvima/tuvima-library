using System.Text.Json;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.Taste;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Profiles;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class ProfileOverviewReadService(
    IProfileService profiles,
    IDatabaseConnection db,
    ISystemActivityRepository activity,
    ITasteProfiler tasteProfiler,
    ITasteOverrideRepository tasteOverrides) : IProfileOverviewReadService
{
    private readonly ProfileOverviewReadRepository _reads = new(db);

    public async Task<ProfileOverviewResponseDto?> GetOverviewAsync(Guid profileId, CancellationToken ct)
    {
        var profile = await profiles.GetProfileAsync(profileId, ct);
        if (profile is null)
        {
            return null;
        }

        var items = ReadProfileOverviewItems(profileId, limit: 80);
        var recentlyAdded = ReadRecentlyAddedItems(limit: 12);
        var libraryCounts = ReadLibraryCounts();
        var profileActivity = await activity.GetRecentByProfileAsync(profileId, 20, ct);
        var tasteResult = await tasteProfiler.GetProfileAsync(profileId, ct);
        var tasteChanges = await tasteOverrides.ListAsync([profileId], ct);
        var completedThreshold = 95d;

        var stats = new ProfileOverviewStatsDto
        {
            TotalItems = items.Count,
            InProgress = items.Count(item => item.ProgressPct > 0 && item.ProgressPct < completedThreshold),
            Completed = items.Count(item => item.ProgressPct >= completedThreshold),
            RecentActivity = profileActivity.Count,
            MediaTypeMix = items
                .GroupBy(item => item.MediaType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase),
            LibraryCounts = libraryCounts,
            ActivityBuckets = profileActivity
                .GroupBy(entry => entry.ActionType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase),
            TopGenres = items
                .SelectMany(item => MediaEngine.Domain.Text.GenreLabels.Split(item.Genre))
                .GroupBy(label => label, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .Take(8)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase),
            ConsumedSeconds = items.Sum(EstimateConsumedSeconds),
            ConsumedSecondsByMediaType = items
                .GroupBy(item => item.MediaType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Sum(EstimateConsumedSeconds), StringComparer.OrdinalIgnoreCase),
        };

        return new ProfileOverviewResponseDto
        {
            Profile = ProfileContractMapper.ToResponse(profile),
            Stats = stats,
            RecentItems = items.Take(12).ToList(),
            ContinueItems = items.Where(item => item.ProgressPct > 0 && item.ProgressPct < completedThreshold).Take(12).ToList(),
            CompletedItems = items.Where(item => item.ProgressPct >= completedThreshold).Take(12).ToList(),
            RecentlyAddedItems = recentlyAdded,
            Activity = profileActivity.Select(entry => new ProfileOverviewActivityDto
            {
                Id = entry.Id,
                OccurredAt = entry.OccurredAt,
                ActionType = entry.ActionType,
                Detail = entry.Detail,
                EntityId = entry.EntityId,
            }).ToList(),
            Taste = tasteResult.Status == Domain.Models.TasteProfileBuildStatus.Generated
                ? ProfileContractMapper.ToResponse(TasteOverrides.Apply(tasteResult.Profile!, tasteChanges.ToList()))
                : null,
        };
    }

    private List<ProfileOverviewItemDto> ReadProfileOverviewItems(Guid profileId, int limit)
    {
        var items = new List<ProfileOverviewItemDto>();
        foreach (var row in _reads.ReadPlayedItems(profileId, limit))
        {
            var assetId = row.AssetId;
            var workId = row.WorkId;
            var mediaType = row.MediaType ?? row.WorkMediaType ?? "Media";
            var ext = ReadExtendedProperties(row.ExtendedPropertiesJson);
            var positionSeconds = ReadDouble(ext, "position_seconds");
            var durationSeconds = ReadDouble(ext, "duration_seconds");

            items.Add(new ProfileOverviewItemDto
            {
                AssetId = assetId,
                WorkId = workId,
                MediaType = mediaType,
                ProgressPct = Math.Clamp(row.ProgressPct ?? 0d, 0d, 100d),
                LastAccessed = row.LastAccessed ?? DateTimeOffset.UtcNow,
                CollectionName = row.CollectionName,
                Title = NormalizeTitle(row.Title),
                Subtitle = row.Subtitle,
                CoverUrl = DisplayArtworkUrlResolver.Resolve(row.CoverUrl, assetId, "cover", state: null),
                Genre = row.Genre,
                PositionSeconds = positionSeconds,
                DurationSeconds = durationSeconds,
                Route = BuildItemRoute(mediaType, assetId, workId),
            });
        }

        return items;
    }

    private List<ProfileOverviewItemDto> ReadRecentlyAddedItems(int limit)
    {
        var items = new List<ProfileOverviewItemDto>();
        foreach (var row in _reads.ReadRecentlyAdded(limit))
        {
            var assetId = row.AssetId;
            var workId = row.WorkId;
            var mediaType = row.MediaType ?? "Media";
            items.Add(new ProfileOverviewItemDto
            {
                AssetId = assetId,
                WorkId = workId,
                MediaType = mediaType,
                Title = NormalizeTitle(row.Title),
                Subtitle = row.Subtitle,
                CoverUrl = DisplayArtworkUrlResolver.Resolve(row.CoverUrl, assetId, "cover", state: null),
                CollectionName = row.CollectionName,
                Genre = row.Genre,
                LastAccessed = row.AddedAt ?? DateTimeOffset.UtcNow,
                AddedAt = row.AddedAt,
                Route = BuildItemRoute(mediaType, assetId, workId),
            });
        }

        return items;
    }

    private Dictionary<string, int> ReadLibraryCounts() => _reads.ReadLibraryCounts();

    private static double EstimateConsumedSeconds(ProfileOverviewItemDto item)
    {
        if (item.PositionSeconds is > 0)
        {
            return item.PositionSeconds.Value;
        }

        if (item.DurationSeconds is > 0)
        {
            return item.DurationSeconds.Value * Math.Clamp(item.ProgressPct, 0d, 100d) / 100d;
        }

        return 0d;
    }

    private static string? BuildItemRoute(string mediaType, Guid assetId, Guid workId)
    {
        var normalized = mediaType.Trim().ToLowerInvariant();
        if (normalized.Contains("book") || normalized.Contains("epub") || normalized.Contains("comic"))
        {
            return $"/read/{assetId}";
        }

        if (normalized.Contains("audio"))
        {
            return $"/details/work/{workId}?context=listen";
        }

        if (normalized.Contains("music"))
        {
            return $"/listen/music?browse=songs&track={workId}";
        }

        if (normalized.Contains("movie") || normalized.Contains("show") || normalized.Contains("tv") || normalized.Contains("episode") || normalized.Contains("video"))
        {
            return $"/watch/player/{workId}";
        }

        return null;
    }

    private static Dictionary<string, string> ReadExtendedProperties(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string NormalizeTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Untitled";
        }

        var fileName = Path.GetFileNameWithoutExtension(value);
        return string.IsNullOrWhiteSpace(fileName) ? value.Trim() : fileName.Trim();
    }

    private static double? ReadDouble(IReadOnlyDictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var raw) && double.TryParse(raw, out var parsed)
            ? parsed
            : null;
    }
}
