using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Diagnostics;
using MediaEngine.Application.TuvimaId;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaIdServiceCollectionExtensions
{
    /// <summary>
    /// Linking to Tuvima ID (spec tuvima-id-sign-in, ID-WP1). The services live in the Application module; this adds the one outbound client every
    /// call to Tuvima goes through. It never follows a redirect (a signed assertion must not be sent anywhere the issuer's own site did not name),
    /// never retries (an assertion works once, so a repeat would look like a stolen one), and reads at most one megabyte of any answer.
    /// Nothing is sent at startup: the feature is silent until an administrator starts linking.
    /// </summary>
    public static IServiceCollection AddTuvimaId(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(new TuvimaIdLinkOptions(LibraryVersion.Current));
        services.AddTuvimaHttpClient(TuvimaIdHttp.ClientName, TimeSpan.FromSeconds(20), addStandardResilience: false)
            .ConfigureHttpClient(client => client.MaxResponseContentBufferSize = 1024 * 1024)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        // Tuvima Social (chat): the same rules, a shorter wait. Chat is a nicety, so a slow Tuvima Social never holds up playback or a screen.
        services.AddTuvimaHttpClient(TuvimaSocialHttp.ClientName, TimeSpan.FromSeconds(8), addStandardResilience: false)
            .ConfigureHttpClient(client => client.MaxResponseContentBufferSize = 64 * 1024)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<ITuvimaIdReturnAddressSource, TuvimaIdReturnAddressSource>();
        services.AddTuvimaIdLinking();
        return services;
    }
}
