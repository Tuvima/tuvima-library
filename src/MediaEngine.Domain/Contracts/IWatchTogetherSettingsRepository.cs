namespace MediaEngine.Domain.Contracts;

/// <summary>
/// What one person chose about Watch Together (watch-together spec D7, section 5). <paramref name="AllowInvites"/> lets others invite them.
/// <paramref name="KidsMayJoin"/> is the parent's yes for a Kid's profile and means nothing for any other profile.
/// </summary>
public sealed record WatchTogetherProfileSettings(bool AllowInvites, bool KidsMayJoin)
{
    /// <summary>Invites allowed, a Kid's profile not allowed to join until a parent says so.</summary>
    public static WatchTogetherProfileSettings Default { get; } = new(true, false);
}

/// <summary>The only stored part of Watch Together: each profile's own setting. Sessions themselves are never stored.</summary>
public interface IWatchTogetherSettingsRepository
{
    /// <summary>The profile's settings, or <see cref="WatchTogetherProfileSettings.Default"/> when it never changed them.</summary>
    Task<WatchTogetherProfileSettings> GetAsync(Guid profileId, CancellationToken ct = default);

    /// <summary>Remembers (or replaces) the settings. Throws <see cref="KeyNotFoundException"/> when the profile does not exist.</summary>
    Task SaveAsync(Guid profileId, WatchTogetherProfileSettings settings, CancellationToken ct = default);

    /// <summary>True once the profile has agreed to the chat first-use card (watch-together spec v5 D34). One yes or no, never any chat.</summary>
    Task<bool> GetChatCardAgreedAsync(Guid profileId, CancellationToken ct = default);

    /// <summary>Records (or clears) the profile's answer to the chat first-use card. Throws <see cref="KeyNotFoundException"/> when the profile does not exist.</summary>
    Task SetChatCardAgreedAsync(Guid profileId, bool agreed, CancellationToken ct = default);
}
