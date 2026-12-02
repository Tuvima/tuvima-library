namespace MediaEngine.Domain.Contracts;

/// <summary>What a person chose for one show: languages and, optionally, a subtitle look as JSON (spec player-conveniences D1, D2).</summary>
public sealed record ShowPlaybackChoice(Guid ShowId, string? AudioLanguage, string? SubtitleLanguage, string? StyleJson);

/// <summary>A person's own name for one track of one file (spec player-conveniences D6).</summary>
public sealed record TrackNameOverride(string Kind, string Key, string Name);

/// <summary>
/// Keeps the player conveniences of one profile (spec player-conveniences): the choice per show, the subtitle timing nudge per file and
/// the person's own track names per file. Everything belongs to one profile and nothing here touches a media file.
/// </summary>
public interface IPlayerConvenienceRepository
{
    Task<ShowPlaybackChoice?> GetShowChoiceAsync(Guid profileId, Guid showId, CancellationToken ct = default);

    /// <summary>Saves the show's choice, replacing any earlier one.</summary>
    Task SaveShowChoiceAsync(Guid profileId, ShowPlaybackChoice choice, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Removes the show's choice; false when there was none.</summary>
    Task<bool> ClearShowChoiceAsync(Guid profileId, Guid showId, CancellationToken ct = default);

    /// <summary>The subtitle nudge of one file in milliseconds; 0 when never nudged.</summary>
    Task<int> GetSubtitleOffsetMillisecondsAsync(Guid profileId, Guid assetId, CancellationToken ct = default);

    /// <summary>Saves the nudge; 0 removes the row.</summary>
    Task SaveSubtitleOffsetMillisecondsAsync(Guid profileId, Guid assetId, int milliseconds, DateTimeOffset now, CancellationToken ct = default);

    Task<IReadOnlyList<TrackNameOverride>> ListTrackNamesAsync(Guid profileId, Guid assetId, CancellationToken ct = default);

    /// <summary>Saves the person's name for one track; a blank name removes it.</summary>
    Task SaveTrackNameAsync(Guid profileId, Guid assetId, TrackNameOverride name, DateTimeOffset now, CancellationToken ct = default);
}
