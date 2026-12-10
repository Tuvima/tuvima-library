using MediaEngine.Application.WatchTogether;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaWatchTogetherAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaWatchTogetherArea(this IServiceCollection services)
    {
        services.AddSingleton<IWatchTogetherSessionService, WatchTogetherSessionService>();
        services.AddScoped<IWatchTogetherAccessService, WatchTogetherAccessService>();

        // Chat (spec watch-together-v4 WT-WP10a): the in-memory chat room per session, and the actions over it. The host registers the publisher that tells the rooms' end and leaves to the chat.
        services.AddSingleton<WatchTogetherChatRooms>();
        services.AddSingleton<IWatchTogetherChatLifecycle>(provider => provider.GetRequiredService<WatchTogetherChatRooms>());
        services.AddScoped<IWatchTogetherChatService, WatchTogetherChatService>();
        services.AddScoped<IWatchTogetherChatCardService, WatchTogetherChatCardService>();
        services.AddScoped<IWatchTogetherService, WatchTogetherService>();
        return services;
    }
}
