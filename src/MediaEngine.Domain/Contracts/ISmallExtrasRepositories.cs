namespace MediaEngine.Domain.Contracts;

/// <summary>Who a household message is for.</summary>
public static class HouseholdMessageAudiences
{
    /// <summary>Every profile, Kids included, including profiles made after the message was sent.</summary>
    public const string Everyone = "everyone";

    /// <summary>Only the profiles the administrator picked.</summary>
    public const string Chosen = "chosen";
}

/// <summary>A short message from an administrator to the household. It is deleted once it expires.</summary>
public sealed record HouseholdMessage(
    Guid Id,
    string Body,
    string Audience,
    Guid? SentByProfileId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>Household messages (spec small-extras D1): short-lived, one row per message, with who it reaches and who closed it.</summary>
public interface IHouseholdMessageRepository
{
    /// <summary>
    /// Stores a message that expires <paramref name="retention"/> after <paramref name="now"/>. A null <paramref name="recipients"/> sends it to
    /// everyone; otherwise only to the listed profiles. Throws <see cref="ArgumentException"/> when a listed profile does not exist.
    /// </summary>
    Task<HouseholdMessage> AddAsync(
        string body,
        IReadOnlyCollection<Guid>? recipients,
        Guid? sentByProfileId,
        DateTimeOffset now,
        TimeSpan retention,
        CancellationToken ct = default);

    /// <summary>The messages this profile may see: not expired, not closed by this profile, addressed to everyone or to this profile. Newest first.</summary>
    Task<IReadOnlyList<HouseholdMessage>> ListForProfileAsync(Guid profileId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Closes a message for one profile. Returns false, saving nothing, when the message is not one this profile may see.</summary>
    Task<bool> DismissAsync(Guid messageId, Guid profileId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Deletes every message that expired at or before <paramref name="now"/> (with its recipients and closures). Returns how many.</summary>
    Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>One person's switches for theme music and the weekly digest. Both are off until the person turns them on.</summary>
public sealed record ProfileExtrasSettings(bool ThemeMusicEnabled, bool DigestEnabled, Guid? DigestCopyToProfileId, DateTimeOffset? DigestEnabledAt)
{
    public static ProfileExtrasSettings Default { get; } = new(false, false, null, null);
}

/// <summary>The per-person switches of the small extras.</summary>
public interface IProfileExtrasRepository
{
    /// <summary>The profile's settings, or <see cref="ProfileExtrasSettings.Default"/> when it never changed them.</summary>
    Task<ProfileExtrasSettings> GetAsync(Guid profileId, CancellationToken ct = default);

    /// <summary>Saves the switches. Throws <see cref="KeyNotFoundException"/> when the profile does not exist. <c>DigestEnabledAt</c> is set when the digest goes from off to on.</summary>
    Task SaveAsync(Guid profileId, bool themeMusicEnabled, bool digestEnabled, Guid? digestCopyToProfileId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The profiles whose weekly digest is on, with when each turned it on.</summary>
    Task<IReadOnlyList<(Guid ProfileId, DateTimeOffset EnabledAt)>> ListDigestProfilesAsync(CancellationToken ct = default);
}

/// <summary>What one person did in a week, as counts only.</summary>
public sealed record WeeklyDigestActivity(
    int WatchedTitles, long WatchedSeconds,
    int ListenedItems, long ListenedSeconds,
    int ReadTitles, long ReadSeconds,
    int FinishedTitles);

/// <summary>A stored weekly digest and whose it is.</summary>
public sealed record StoredWeeklyDigest(
    Guid Id,
    Guid ProfileId,
    string ProfileName,
    string WeekStart,
    DateTimeOffset GeneratedAt,
    string PayloadJson);

/// <summary>Weekly digests (spec small-extras D4): built once per person per week from local data.</summary>
public interface IWeeklyDigestRepository
{
    /// <summary>True when this person already has a digest row for the week that begins on <paramref name="weekStart"/> (yyyy-MM-dd).</summary>
    Task<bool> ExistsAsync(Guid profileId, string weekStart, CancellationToken ct = default);

    /// <summary>What the person watched, listened to and read between the two moments. Vault items are never counted.</summary>
    Task<WeeklyDigestActivity> GetActivityAsync(Guid profileId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>Stores a digest. Returns false, changing nothing, when the person already has one for that week.</summary>
    Task<bool> AddAsync(Guid profileId, string weekStart, DateTimeOffset generatedAt, string payloadJson, CancellationToken ct = default);

    /// <summary>
    /// The digests this viewer may see that were generated at or after <paramref name="generatedSince"/> and that the viewer has not closed:
    /// their own, and those of a Kids profile whose digest is also sent to them. Newest first.
    /// </summary>
    Task<IReadOnlyList<StoredWeeklyDigest>> ListForViewerAsync(Guid viewerProfileId, DateTimeOffset generatedSince, CancellationToken ct = default);

    /// <summary>Closes a digest for one viewer. Returns false, saving nothing, when it is not one this viewer may see.</summary>
    Task<bool> DismissAsync(Guid digestId, Guid viewerProfileId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Deletes digests generated before <paramref name="before"/>. Returns how many.</summary>
    Task<int> DeleteGeneratedBeforeAsync(DateTimeOffset before, CancellationToken ct = default);
}
