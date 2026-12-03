using MediaEngine.Application.TuvimaId;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaIdServiceCollectionExtensions
{
    /// <summary>
    /// Linking to Tuvima ID (spec tuvima-id-sign-in, ID-WP1): the settings, the server key, the link, the discovery reader and the one client
    /// later packets use to call Tuvima ID as a linked server. Nothing here starts work on its own: no hosted service, no call at startup, and
    /// every call checks that the feature is configured and the server is linked first. The host registers the named HTTP client
    /// (<see cref="TuvimaIdHttp.ClientName"/>), the link repository, the keys store, the clock, <see cref="TuvimaIdLinkOptions"/> and the <see cref="ITuvimaIdReturnAddressSource"/> (the server's own home-network addresses).
    /// </summary>
    public static IServiceCollection AddTuvimaIdLinking(this IServiceCollection services)
    {
        services.AddSingleton<TuvimaIdConfigurationProvider>();
        services.AddSingleton<ITuvimaIdServerKeys, TuvimaIdServerKeys>();
        services.AddSingleton<TuvimaIdLocalLink>();
        services.AddSingleton<ITuvimaIdDiscovery, TuvimaIdDiscovery>();
        services.AddSingleton<TuvimaIdServerClient>();
        services.AddSingleton<ITuvimaIdServerClient>(provider => provider.GetRequiredService<TuvimaIdServerClient>());
        services.AddSingleton<ITuvimaIdReturnAddressService, TuvimaIdReturnAddressService>();
        services.AddSingleton<ITuvimaIdSignInService, TuvimaIdSignInService>();
        services.AddSingleton<ITuvimaIdLinkService, TuvimaIdLinkService>();

        // After a restore from Tuvima Cloud the restored server key is replaced at once (spec tuvima-cloud-backup CB-WP4). Nothing runs on its own here:
        // the backup area's worker asks for it, and it does nothing unless a restore left its marker.
        services.AddSingleton(provider => new TuvimaIdRestoredKeyRotation(
            provider.GetRequiredService<ITuvimaIdServerKeys>(),
            provider.GetRequiredService<ITuvimaIdLinkService>(),
            () => provider.GetRequiredService<MediaEngine.Domain.Contracts.IConfigurationLoader>().ConfigDirectoryPath,
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TuvimaIdRestoredKeyRotation>>()));
        return services;
    }
}
