using System.Text.Json;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Storage;

namespace MediaEngine.Application.WatchTogether;

/// <summary>
/// How far the announcements reach through signed webhooks: how many switched-on webhooks listen to at least one Watch Together event.
/// Settings shows the number beside the Applications row so the administrator sees whether anything outside is listening.
/// </summary>
public sealed class WatchTogetherAnnouncementReach(ApplicationWebhookRepository webhooks)
{
    public async Task<int> CountReceivingWebhooksAsync(CancellationToken ct)
    {
        var receiving = 0;
        foreach (var webhook in await webhooks.ListAsync(null, ct).ConfigureAwait(false))
        {
            if (!webhook.IsEnabled)
            {
                continue;
            }

            var types = JsonSerializer.Deserialize<string[]>(webhook.EventTypesJson) ?? [];
            if (types.Any(type => type.StartsWith(WatchTogetherAnnouncementEvents.Prefix, StringComparison.Ordinal)))
            {
                receiving++;
            }
        }

        return receiving;
    }
}
