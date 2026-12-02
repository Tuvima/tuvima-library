using System.Globalization;
using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Music;

/// <summary>One internet radio station as the directory described it.</summary>
public sealed record InternetRadioStation(
    string StationUuid,
    string Name,
    string StreamUrl,
    string? HomepageUrl,
    string? FaviconUrl,
    string? Country,
    string? Tags,
    string? Codec,
    int? BitrateKbps);

/// <summary>The optional internet radio directory's switch and each person's favourite stations (<c>internet_radio_settings</c>, <c>internet_radio_favourites</c>).</summary>
public sealed class InternetRadioRepository(IDatabaseConnection database)
{
    /// <summary>True only when an administrator turned internet radio on. No row means off.</summary>
    public Task<bool> IsEnabledAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var enabled = connection.ExecuteScalar<long?>(new CommandDefinition("SELECT enabled FROM internet_radio_settings WHERE id = 1;", cancellationToken: ct));
        return Task.FromResult(enabled == 1);
    }

    public Task SetEnabledAsync(bool enabled, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO internet_radio_settings(id, enabled, updated_at) VALUES (1, @enabled, @updatedAt)
                ON CONFLICT(id) DO UPDATE SET enabled = excluded.enabled, updated_at = excluded.updated_at;
                """,
                new { enabled = enabled ? 1 : 0, updatedAt = Iso(now) }, transaction, cancellationToken: token));
        }, ct);

    /// <summary>The person's favourites, newest first.</summary>
    public Task<IReadOnlyList<InternetRadioStation>> ListFavouritesAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<StationRow>(new CommandDefinition(
            """
            SELECT station_uuid AS StationUuid, name AS Name, stream_url AS StreamUrl, homepage_url AS HomepageUrl, favicon_url AS FaviconUrl,
                   country AS Country, tags AS Tags, codec AS Codec, bitrate_kbps AS BitrateKbps
            FROM internet_radio_favourites WHERE profile_id = @profileId ORDER BY added_at DESC, name;
            """,
            new { profileId }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<InternetRadioStation>>([.. rows.Select(row => new InternetRadioStation(
            row.StationUuid, row.Name, row.StreamUrl, row.HomepageUrl, row.FaviconUrl, row.Country, row.Tags, row.Codec, row.BitrateKbps))]);
    }

    /// <summary>Adds (or refreshes) a favourite. Throws <see cref="KeyNotFoundException"/> when the profile does not exist.</summary>
    public Task AddFavouriteAsync(Guid profileId, InternetRadioStation station, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>(new CommandDefinition(
                    "SELECT COUNT(1) FROM profiles WHERE id = @profileId;", new { profileId }, transaction, cancellationToken: token)) == 0)
            {
                throw new KeyNotFoundException($"Profile '{profileId:D}' was not found.");
            }

            connection.Execute(new CommandDefinition(
                """
                INSERT INTO internet_radio_favourites(profile_id, station_uuid, name, stream_url, homepage_url, favicon_url, country, tags, codec, bitrate_kbps, added_at)
                VALUES (@profileId, @StationUuid, @Name, @StreamUrl, @HomepageUrl, @FaviconUrl, @Country, @Tags, @Codec, @BitrateKbps, @addedAt)
                ON CONFLICT(profile_id, station_uuid) DO UPDATE SET
                    name = excluded.name, stream_url = excluded.stream_url, homepage_url = excluded.homepage_url, favicon_url = excluded.favicon_url,
                    country = excluded.country, tags = excluded.tags, codec = excluded.codec, bitrate_kbps = excluded.bitrate_kbps;
                """,
                new
                {
                    profileId, station.StationUuid, station.Name, station.StreamUrl, station.HomepageUrl, station.FaviconUrl, station.Country,
                    station.Tags, station.Codec, station.BitrateKbps, addedAt = Iso(now),
                }, transaction, cancellationToken: token));
        }, ct);

    /// <summary>Removes a favourite. Returns false when the person did not have it.</summary>
    public Task<bool> RemoveFavouriteAsync(Guid profileId, string stationUuid, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "DELETE FROM internet_radio_favourites WHERE profile_id = @profileId AND station_uuid = @stationUuid;",
                new { profileId, stationUuid }, transaction, cancellationToken: token)) > 0, ct);

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private sealed class StationRow
    {
        public string StationUuid { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string StreamUrl { get; init; } = string.Empty;
        public string? HomepageUrl { get; init; }
        public string? FaviconUrl { get; init; }
        public string? Country { get; init; }
        public string? Tags { get; init; }
        public string? Codec { get; init; }
        public int? BitrateKbps { get; init; }
    }
}
