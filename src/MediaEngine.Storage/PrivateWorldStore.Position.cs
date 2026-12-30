using Dapper;

namespace MediaEngine.Storage;

public sealed partial class PrivateWorldStore
{
    // A paired replay is evidence only for the revision it actually installed, never for a later
    // Dashboard save, a disputed position or the same asset id pointing at a different file.
    public (string? Device, long Ticks, double Percent, string? Properties) Confirmed(WorldFile file, Guid profile) =>
        _observer.QuerySingleOrDefault<(string?, long, double, string?)>("""
            SELECT d.device_name,p.recorded_ticks,u.progress_pct,u.extended_properties
            FROM user_states u JOIN offline_progress p ON p.profile_id=u.user_id AND p.asset_id=u.asset_id
              AND p.applied_revision=u.revision AND p.candidate IS NULL
            JOIN client_devices d ON d.id=p.device_id AND d.profile_id=p.profile_id AND d.revoked_at IS NULL
            WHERE u.user_id=@profile AND u.asset_id=@Asset AND u.content_hash=@Hash
              AND NOT EXISTS (SELECT 1 FROM offline_progress c WHERE c.profile_id=u.user_id
                    AND c.asset_id=u.asset_id AND c.candidate IS NOT NULL)
            ORDER BY p.recorded_ticks DESC LIMIT 1
            """, new { profile, file.Asset, file.Hash });

    public bool IsEpisode(WorldFile file, int episode) =>
        _observer.ExecuteScalar<string?>("""
            SELECT value FROM canonical_values WHERE entity_id IN (@Asset,@Work) AND key='episode_number'
            ORDER BY CASE WHEN entity_id=@Asset THEN 0 ELSE 1 END LIMIT 1
            """, new { file.Asset, file.Work }) is { } value && int.TryParse(value, out var number) && number == episode;
}
