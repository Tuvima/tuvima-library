using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed partial class UserStateRepository
{
    // Keep receipt, comparison, resume and consumption history in the same writer transaction.
    public Task<ProgressReplay> ReplayAsync(UserState candidate, Guid deviceId, DateTimeOffset deviceTime,
        long? baseRevision, Func<UserState?, bool>? requiresReview = null, CancellationToken ct = default)
    {
        return _db.ExecuteWriteAsync((conn, tx, _) =>
            Replay(conn, tx, candidate, deviceId, deviceTime, baseRevision, requiresReview), ct);
    }

    internal static ProgressReplay Replay(SqliteConnection conn, SqliteTransaction tx, UserState candidate,
        Guid deviceId, DateTimeOffset deviceTime, long? baseRevision, Func<UserState?, bool>? requiresReview = null,
        Guid? receiptId = null)
    {
        var profileId = candidate.UserId;
        var assetId = candidate.AssetId;
        var ticks = deviceTime.UtcTicks;
        var locator = Locator(candidate);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { ticks, candidate.ContentHash, locator }))));
        var current = Read(conn, tx, profileId, assetId);
        var receipt = conn.QuerySingleOrDefault<int?>("""
            SELECT candidate IS NOT NULL FROM offline_progress
            WHERE profile_id=@profileId AND asset_id=@assetId AND device_id=@deviceId AND fingerprint=@fingerprint
            """, new { profileId, assetId, deviceId, fingerprint }, tx);
        if (receipt.HasValue)
        {
            return new ProgressReplay(current, receipt == 1);
        }

        // Only clients that omitted the version send the empty sentinel. Keep
        // their retry identity independent of any changes to the server file.
        if (candidate.ContentHash.Length == 0)
        {
            candidate.ContentHash = conn.ExecuteScalar<string>("""
                SELECT content_hash FROM media_assets
                WHERE id=@assetId AND NOT EXISTS (
                    SELECT 1 FROM offline_replaced_assets WHERE asset_id=@assetId)
                """, new { assetId }, tx) ?? string.Empty;
        }

        var sameVersion = VersionMatches(conn, tx, candidate, current);
        var revision = current?.Revision ?? 0;
        var unchanged = sameVersion && current is not null && Locator(current) == locator;
        var trusted = baseRevision == revision || (baseRevision is null && (current is null ||
            FollowsOwnReplay(conn, tx, profileId, assetId, deviceId, revision, ticks)));
        var pending = !unchanged && (!trusted || !sameVersion || requiresReview?.Invoke(current) == true);
        long? applied = null;
        if (!pending && !unchanged)
        {
            candidate.Revision = revision;
            Save(conn, tx, candidate);
            current = candidate;
            applied = candidate.Revision;
        }

        conn.Execute("""
            INSERT INTO offline_progress(id, profile_id, asset_id, device_id, fingerprint, candidate, applied_revision, recorded_ticks)
            VALUES(@id, @profileId, @assetId, @deviceId, @fingerprint, @payload, @applied, @ticks)
            """, new
        {
            id = receiptId ?? Guid.NewGuid(),
            profileId,
            assetId,
            deviceId,
            fingerprint,
            applied,
            ticks,
            payload = pending ? JsonSerializer.Serialize(candidate) : null,
        }, tx);
        return new ProgressReplay(current, pending);
    }

    // Older heartbeats have no revision. A later sample can follow this device's own
    // accepted replay only while that exact revision still stands and no choice is open.
    private static bool FollowsOwnReplay(SqliteConnection conn, SqliteTransaction tx, Guid profileId,
        Guid assetId, Guid deviceId, long revision, long ticks) =>
        conn.ExecuteScalar<int>("""
            SELECT EXISTS(SELECT 1 FROM offline_progress
                WHERE profile_id=@profileId AND asset_id=@assetId AND device_id=@deviceId
                  AND applied_revision=@revision AND recorded_ticks<@ticks)
              AND NOT EXISTS(SELECT 1 FROM offline_progress
                WHERE profile_id=@profileId AND asset_id=@assetId AND candidate IS NOT NULL)
            """, new { profileId, assetId, deviceId, revision, ticks }, tx) == 1;

    public Task<IReadOnlyList<PendingProgress>> GetPendingAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var rows = conn.Query<(Guid Id, string? DeviceName, string Candidate, Guid AssetId)>("""
            SELECT p.id, d.device_name, p.candidate, p.asset_id
            FROM offline_progress p
            LEFT JOIN client_devices d ON d.id=p.device_id AND d.profile_id=p.profile_id
            WHERE p.profile_id=@profileId AND p.candidate IS NOT NULL
            ORDER BY p.rowid
            """, new { profileId });
        var result = new List<PendingProgress>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = ReadCandidate(row.Candidate, profileId, row.AssetId);
            var current = Read(conn, null, profileId, candidate.AssetId);
            var source = current is null ? null : conn.ExecuteScalar<string>("""
                SELECT d.device_name FROM offline_progress p
                JOIN client_devices d ON d.id=p.device_id AND d.profile_id=p.profile_id
                WHERE p.profile_id=@profileId AND p.asset_id=@AssetId AND p.applied_revision=@Revision
                """, new { profileId, current.AssetId, current.Revision });
            if (source is null && current is not null &&
                Guid.TryParse(current.ExtendedProperties.GetValueOrDefault("player_device_id"), out var player))
            {
                source = conn.ExecuteScalar<string>(
                    "SELECT device_name FROM client_devices WHERE id=@player AND profile_id=@profileId",
                    new { player, profileId });
            }
            result.Add(new(row.Id, row.DeviceName, candidate, current, VersionMatches(conn, null, candidate, current), source));
        }
        return Task.FromResult<IReadOnlyList<PendingProgress>>(result);
    }

    public Task<bool> ResolveAsync(Guid profileId, Guid assetId, Guid receiptId, long expectedRevision,
        bool useDevice, CancellationToken ct = default) =>
        _db.ExecuteWriteAsync((conn, tx, _) =>
        {
            var json = conn.QuerySingleOrDefault<string>("""
                SELECT candidate FROM offline_progress
                WHERE id=@receiptId AND profile_id=@profileId AND asset_id=@assetId
                """, new { receiptId, profileId, assetId }, tx);
            var current = Read(conn, tx, profileId, assetId);
            if (json is null || (current?.Revision ?? 0) != expectedRevision)
            {
                return false;
            }

            long? applied = null;
            if (useDevice)
            {
                var candidate = ReadCandidate(json, profileId, assetId);
                if (!VersionMatches(conn, tx, candidate, current))
                {
                    return false;
                }
                candidate.Revision = expectedRevision;
                Save(conn, tx, candidate);
                applied = candidate.Revision;
            }

            // Only the delivery whose latest push is being accepted can continue from this revision.
            conn.Execute("""
                UPDATE reader_deliveries SET confirmed_revision=coalesce(@applied,confirmed_revision),pending_receipt=NULL
                WHERE profile_id=@profileId AND asset_id=@assetId AND pending_receipt=@receiptId
                """, new { profileId, assetId, receiptId, applied }, tx);
            conn.Execute("UPDATE offline_progress SET candidate=NULL, applied_revision=@applied WHERE id=@receiptId",
                new { receiptId, applied }, tx);
            return true;
        }, ct);

    // A restore can rebind the asset. Only the scoped relational keys identify the target.
    private static UserState ReadCandidate(string json, Guid profileId, Guid assetId)
    {
        var candidate = JsonSerializer.Deserialize<UserState>(json)!;
        candidate.UserId = profileId;
        candidate.AssetId = assetId;
        return candidate;
    }

    private static bool VersionMatches(SqliteConnection conn, SqliteTransaction? tx, UserState candidate, UserState? current) =>
        !string.IsNullOrWhiteSpace(candidate.ContentHash) &&
        (current is null || current.ContentHash == candidate.ContentHash) &&
        candidate.ContentHash == conn.ExecuteScalar<string>(
            "SELECT content_hash FROM media_assets WHERE id=@AssetId", new { candidate.AssetId }, tx);

    private static string Locator(UserState state)
    {
        var location = Position(state);
        return state.ProgressPct >= 100 ? "finished:" + location : location;
    }

    private static string Position(UserState state)
    {
        // ReaderLocation identifies the paragraph only. Retain the precise offset too.
        // Ranges and foreign locators stay opaque, including fields unknown to this server.
        var properties = state.ExtendedProperties;
        if (properties.TryGetValue("cfi", out var cfi) && ReaderLocation.TryParse(cfi) is { } point)
        {
            return JsonSerializer.Serialize(new { point.Chapter, point.Paragraph, cfi });
        }

        var fields = properties.Where(pair => pair.Key is not
            ("updated_at" or "player_device_id" or "player_client" or "reader_session_id" or "player_session_id"
             or "playback_state" or "hide_continue" or "blocked_player_session_id" or "status_changed_at"
             or "audiobook_start_kind" or "duration_seconds" or "media_kind" or "reader" or "reading_sync"))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        if (fields.All(pair => pair.Key is "page" or "last_page_read" or "position_seconds"))
        {
            // A reader's elapsed seconds are not a page locator. For a timed asset
            // compare seconds directly, even when the devices round percentages differently.
            var page = properties.GetValueOrDefault("page") ?? properties.GetValueOrDefault("last_page_read");
            if (int.TryParse(page, CultureInfo.InvariantCulture, out var number) && number > 0)
            {
                return FormattableString.Invariant($"page:{number}");
            }
            if (fields.Length == 1 && fields[0].Key == "position_seconds"
                && properties.GetValueOrDefault("media_kind") != "reading"
                && decimal.TryParse(fields[0].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                && seconds >= 0)
            {
                return FormattableString.Invariant($"time:{seconds:G29}");
            }
        }
        return JsonSerializer.Serialize(new { state.ProgressPct, fields });
    }
}
