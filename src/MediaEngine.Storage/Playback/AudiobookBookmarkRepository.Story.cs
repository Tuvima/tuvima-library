using Dapper;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Storage.Playback;

public sealed partial class AudiobookBookmarkRepository
{
    public sealed class PersonalMark
    {
        public Guid Id { get; init; }
        public Guid Asset { get; init; }
        public Guid Work { get; init; }
        public Guid? Narration { get; init; }
        public string? Label { get; init; }
        public string? Title { get; init; }
        public double Seconds { get; init; }
        public StoryMark ToMark() => new(Id, Asset, Work, Title ?? "", Label, Seconds);
    }

    // Do not use the pooled Everyone list. Even an administrator sees only
    // their own placements. Filter access again before sending any reference.
    public PersonalMark[] StoryMarks(Guid profile, Guid asset, Guid work, double seconds, bool choices)
    {
        using var db = _db.CreateConnection();
        return db.Query<PersonalMark>("""
            WITH recent AS (
                SELECT id, story_audio_id FROM audiobook_bookmarks
                WHERE profile_id=@profile AND asset_id=@asset AND work_id=@work
                  AND position_kind='time' AND is_global=0 AND position_seconds BETWEEN 0 AND @seconds
                ORDER BY position_seconds DESC, id LIMIT 6
            )
            SELECT b.id Id, b.asset_id Asset, b.work_id Work, b.label Label, b.position_seconds Seconds,
                   b.story_audio_id Narration,
                   (SELECT value FROM canonical_values WHERE entity_id=b.asset_id AND key='title') Title
            FROM audiobook_bookmarks b
            WHERE b.profile_id=@profile AND b.is_global=0 AND b.position_kind='time'
              AND (b.id IN (SELECT id FROM recent) OR b.id IN (SELECT story_audio_id FROM recent)
                   OR b.story_audio_id IN (SELECT id FROM recent) OR (@choices AND b.asset_id<>@asset))
            ORDER BY b.created_at DESC, b.id
            """, new { profile, asset, work, seconds, choices }).ToArray();
    }

    // A scene has one optional narration reference. Several scenes may point
    // to the same passage. Moving/deleting either bookmark invalidates the link.
    public Task<bool> LinkStoryAsync(Guid profile, Guid scene, Guid sceneAsset, Guid? narration,
        Guid? audioAsset, CancellationToken ct, Guid? removeNarration = null) =>
        _db.ExecuteWriteAsync((db, tx, _) => db.Execute("""
            UPDATE audiobook_bookmarks SET story_audio_id=@narration
            WHERE id=@scene AND profile_id=@profile AND asset_id=@sceneAsset
              AND position_kind='time' AND is_global=0
              AND ((@narration IS NULL AND story_audio_id=@removeNarration) OR (story_audio_id IS NULL AND @sceneAsset<>@audioAsset AND EXISTS (
                  SELECT 1 FROM audiobook_bookmarks a
                  WHERE a.id=@narration AND a.profile_id=@profile AND a.asset_id=@audioAsset
                    AND a.position_kind='time' AND a.is_global=0)))
            """, new { profile, scene, sceneAsset, narration, audioAsset, removeNarration }, tx) == 1, ct);
}
