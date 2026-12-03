using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Music;

/// <summary>A person's Familiar / Mixed / Adventurous choice for radio, backed by <c>profile_radio_settings</c>. A person with no row gets Mixed.</summary>
public sealed class RadioSettingsRepository(IDatabaseConnection database)
{
    public const string Familiar = "Familiar";
    public const string Mixed = "Mixed";
    public const string Adventurous = "Adventurous";

    public static bool IsKnownVariety(string? value) =>
        value is Familiar or Mixed or Adventurous;

    public Task<string> GetVarietyAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var value = connection.QuerySingleOrDefault<string>(new CommandDefinition(
            "SELECT variety FROM profile_radio_settings WHERE profile_id = @profileId;", new { profileId }, cancellationToken: ct));
        return Task.FromResult(IsKnownVariety(value) ? value! : Mixed);
    }

    /// <summary>Saves the choice. Throws <see cref="KeyNotFoundException"/> when the profile does not exist and <see cref="ArgumentException"/> for an unknown choice.</summary>
    public Task SaveVarietyAsync(Guid profileId, string variety, DateTimeOffset now, CancellationToken ct = default)
    {
        if (!IsKnownVariety(variety))
        {
            throw new ArgumentException("The radio choice must be Familiar, Mixed or Adventurous.", nameof(variety));
        }

        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>(new CommandDefinition(
                    "SELECT COUNT(1) FROM profiles WHERE id = @profileId;", new { profileId }, transaction, cancellationToken: token)) == 0)
            {
                throw new KeyNotFoundException($"Profile '{profileId:D}' was not found.");
            }

            connection.Execute(new CommandDefinition(
                """
                INSERT INTO profile_radio_settings(profile_id, variety, updated_at) VALUES (@profileId, @variety, @updatedAt)
                ON CONFLICT(profile_id) DO UPDATE SET variety = excluded.variety, updated_at = excluded.updated_at;
                """,
                new { profileId, variety, updatedAt = now.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture) },
                transaction, cancellationToken: token));
        }, ct);
    }
}
