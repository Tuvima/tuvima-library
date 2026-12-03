using System.Globalization;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>SQLite implementation of <see cref="IProfileExtrasRepository"/>, backed by <c>profile_extras_settings</c>.</summary>
public sealed class ProfileExtrasRepository(IDatabaseConnection db) : IProfileExtrasRepository
{
    public Task<ProfileExtrasSettings> GetAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var row = connection.QuerySingleOrDefault<SettingsRow>(new CommandDefinition(
            """
            SELECT theme_music_enabled AS ThemeMusic, digest_enabled AS Digest,
                   digest_copy_to_profile_id AS CopyTo, digest_enabled_at AS EnabledAt
              FROM profile_extras_settings WHERE profile_id = @profileId;
            """,
            new { profileId }, cancellationToken: ct));
        return Task.FromResult(row is null
            ? ProfileExtrasSettings.Default
            : new ProfileExtrasSettings(row.ThemeMusic == 1, row.Digest == 1, row.CopyTo, ParseOrNull(row.EnabledAt)));
    }

    public Task SaveAsync(
        Guid profileId, bool themeMusicEnabled, bool digestEnabled, Guid? digestCopyToProfileId, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>(new CommandDefinition(
                    "SELECT COUNT(1) FROM profiles WHERE id = @profileId;", new { profileId }, transaction, cancellationToken: token)) == 0)
            {
                throw new KeyNotFoundException($"Profile '{profileId:D}' was not found.");
            }

            var previous = connection.QuerySingleOrDefault<SettingsRow>(new CommandDefinition(
                "SELECT digest_enabled AS Digest, digest_enabled_at AS EnabledAt FROM profile_extras_settings WHERE profile_id = @profileId;",
                new { profileId }, transaction, cancellationToken: token));
            // The moment the digest went from off to on is kept while it stays on.
            var enabledAt = !digestEnabled ? null : previous is { Digest: 1 } ? previous.EnabledAt : HouseholdMessageRepository.Iso(now);
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO profile_extras_settings
                    (profile_id, theme_music_enabled, digest_enabled, digest_copy_to_profile_id, digest_enabled_at, updated_at)
                VALUES (@profileId, @themeMusic, @digest, @copyTo, @enabledAt, @updatedAt)
                ON CONFLICT(profile_id) DO UPDATE SET
                    theme_music_enabled = excluded.theme_music_enabled,
                    digest_enabled = excluded.digest_enabled,
                    digest_copy_to_profile_id = excluded.digest_copy_to_profile_id,
                    digest_enabled_at = excluded.digest_enabled_at,
                    updated_at = excluded.updated_at;
                """,
                new
                {
                    profileId,
                    themeMusic = themeMusicEnabled ? 1 : 0,
                    digest = digestEnabled ? 1 : 0,
                    copyTo = digestEnabled ? digestCopyToProfileId : null,
                    enabledAt,
                    updatedAt = HouseholdMessageRepository.Iso(now),
                }, transaction, cancellationToken: token));
        }, ct);

    public Task<IReadOnlyList<(Guid ProfileId, DateTimeOffset EnabledAt)>> ListDigestProfilesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var rows = connection.Query<(Guid ProfileId, string? EnabledAt)>(new CommandDefinition(
            "SELECT profile_id AS ProfileId, digest_enabled_at AS EnabledAt FROM profile_extras_settings WHERE digest_enabled = 1 ORDER BY profile_id;",
            cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<(Guid ProfileId, DateTimeOffset EnabledAt)>>(
            rows.Select(row => (row.ProfileId, ParseOrNull(row.EnabledAt) ?? DateTimeOffset.MinValue)).ToList());
    }

    private static DateTimeOffset? ParseOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private sealed class SettingsRow
    {
        public int ThemeMusic { get; set; }
        public int Digest { get; set; }
        public Guid? CopyTo { get; set; }
        public string? EnabledAt { get; set; }
    }
}
