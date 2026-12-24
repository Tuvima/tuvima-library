using Dapper;

namespace MediaEngine.Storage;

public sealed partial class MediaAssetRepository
{
    public Task<string?> GetMusicCopyDecisionAsync(Guid profileId, Guid first, Guid second, string recordingKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (first.CompareTo(second) > 0)
        {
            (first, second) = (second, first);
        }
        using var connection = _db.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<string>("""
            SELECT decision FROM music_copy_reviews
            WHERE profile_id = @profileId AND first_asset_id = @first AND second_asset_id = @second AND recording_key = @recordingKey;
            """, new { profileId, first, second, recordingKey }));
    }

    public Task SetMusicCopyDecisionAsync(Guid profileId, Guid first, Guid second, string recordingKey, string decision, CancellationToken ct)
    {
        if (first == second || decision is not ("keep" or "alternate" or "ignore" or "clear"))
        {
            throw new ArgumentException("Choose two distinct files and a supported review action.");
        }
        if (first.CompareTo(second) > 0)
        {
            (first, second) = (second, first);
        }
        return _db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(decision == "clear" ? """
                DELETE FROM music_copy_reviews
                WHERE profile_id = @profileId AND first_asset_id = @first AND second_asset_id = @second;
                """ : """
                INSERT INTO music_copy_reviews(profile_id, first_asset_id, second_asset_id, recording_key, decision)
                VALUES (@profileId, @first, @second, @recordingKey, @decision)
                ON CONFLICT(profile_id, first_asset_id, second_asset_id)
                DO UPDATE SET recording_key = excluded.recording_key, decision = excluded.decision;
                """, new { profileId, first, second, recordingKey, decision }, transaction);
        }, ct);
    }
}
