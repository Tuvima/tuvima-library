using System.Text.Json;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.WatchTogether;

/// <summary>
/// The administrator's saved Watch Together announcement choices (watch-together spec v2 D15, D18, D20). Where each event goes is the
/// ordinary Notifications routing and the ordinary webhook list; this holds only what is specific to Watch Together.
/// </summary>
public sealed class WatchTogetherAnnouncementSettings
{
    /// <summary>The one switch (D20): nothing about Watch Together leaves this computer while it is on.</summary>
    public bool AllOff { get; set; }

    /// <summary>Whether announcements may name the film or episode. Off until the administrator approves it.</summary>
    public bool AllowTitles { get; set; }

    /// <summary>Kid's profiles whose sessions a parent chose not to announce (D18). Announced unless listed.</summary>
    public List<Guid> SilencedKidProfileIds { get; set; } = [];

    public bool IsSilenced(Guid profileId) => SilencedKidProfileIds.Contains(profileId);

    /// <summary>What to use when the saved row is damaged: nothing leaves until the administrator looks again.</summary>
    public static WatchTogetherAnnouncementSettings FailClosed() => new() { AllOff = true };
}

/// <summary>Reads and writes <see cref="WatchTogetherAnnouncementSettings"/>.</summary>
public interface IWatchTogetherAnnouncementSettingsSource
{
    Task<WatchTogetherAnnouncementSettings> LoadAsync(CancellationToken ct = default);

    Task SaveAsync(WatchTogetherAnnouncementSettings settings, CancellationToken ct = default);
}

/// <summary>Keeps the settings in the notification settings table under their own key, so no new table is needed.</summary>
public sealed class WatchTogetherAnnouncementSettingsSource(
    INotificationRepository repository,
    TimeProvider clock,
    ILogger<WatchTogetherAnnouncementSettingsSource> logger) : IWatchTogetherAnnouncementSettingsSource
{
    internal const string Key = "watch_together_announcements";

    public async Task<WatchTogetherAnnouncementSettings> LoadAsync(CancellationToken ct = default)
    {
        var json = await repository.GetSettingAsync(Key, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new WatchTogetherAnnouncementSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<WatchTogetherAnnouncementSettings>(json, MediaEngineJson.Web) ?? new WatchTogetherAnnouncementSettings();
        }
        catch (JsonException ex)
        {
            // A damaged row must not let titles or a silenced Kid's session leave by accident, so announcements stay off until it is saved again.
            logger.LogWarning(ex, "The Watch Together announcement settings could not be read, so announcements are off until they are saved again.");
            return WatchTogetherAnnouncementSettings.FailClosed();
        }
    }

    public Task SaveAsync(WatchTogetherAnnouncementSettings settings, CancellationToken ct = default) =>
        repository.SetSettingAsync(Key, JsonSerializer.Serialize(settings, MediaEngineJson.Web), clock.GetUtcNow(), ct);
}
