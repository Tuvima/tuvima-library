using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.WatchTogether;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaWatchTogetherServiceCollectionExtensions
{
    /// <summary>
    /// Watch Together (watch-together spec v1 WP1 and WP2): the in-memory rooms and the Engine clock, the permission rules, the live channel
    /// that pushes room changes to members, and the once-a-second sweep. Rooms live in memory only and are never stored; the one stored thing is
    /// each profile's own setting (<c>IWatchTogetherSettingsRepository</c>, registered with the other repositories).
    /// </summary>
    public static IServiceCollection AddTuvimaWatchTogether(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        // One object is both the publisher the rooms call and the presence list the invite window reads; it needs the live channel's hub and registry.
        services.AddSingleton<WatchTogetherLiveChannel>();
        // The rooms publish through the chat-aware publisher: it passes everything to the live channel and also closes a session's chat room when it ends and removes a seat when a profile leaves.
        services.AddSingleton<IWatchTogetherPublisher>(provider => new WatchTogetherChatPublisher(
            provider.GetRequiredService<WatchTogetherLiveChannel>(),
            provider.GetRequiredService<IWatchTogetherChatLifecycle>(),
            provider.GetRequiredService<ILogger<WatchTogetherChatPublisher>>()));
        services.AddSingleton<IWatchTogetherPresence>(provider => provider.GetRequiredService<WatchTogetherLiveChannel>());
        services.AddTuvimaWatchTogetherArea();
        services.AddHostedService<WatchTogetherSweepWorker>();

        // What the rooms tell the outside (Notifications and signed webhooks): spec v2 WP7. Lives in the Application module.
        services.AddTuvimaWatchTogetherAnnouncements();

        // Scoped because the title rule is the catalogue's own request-scoped authorization.
        services.AddScoped<IWatchTogetherTitleAccess, CatalogueWatchTogetherTitleAccess>();
        return services;
    }
}
