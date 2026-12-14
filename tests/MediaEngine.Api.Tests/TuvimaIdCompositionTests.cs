using MediaEngine.Application.TuvimaId;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>How the Engine wires its one outbound client for Tuvima ID (spec tuvima-id-sign-in, ID-WP1).</summary>
public sealed class TuvimaIdCompositionTests
{
    [Fact]
    public void TheTuvimaIdClient_NeverFollowsARedirect_NeverRetries_AndCapsWhatItReads()
    {
        var services = EngineCompositionValidationTests.BuildFullComposition();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var options = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(TuvimaIdHttp.ClientName);

        using var client = new HttpClient();
        foreach (var action in options.HttpClientActions)
        {
            action(client);
        }

        Assert.Equal(TimeSpan.FromSeconds(20), client.Timeout);
        Assert.Equal(1024 * 1024, client.MaxResponseContentBufferSize);

        // The only handler step is the primary handler: no resilience step that could send an assertion twice.
        Assert.Single(options.HttpMessageHandlerBuilderActions);
        var builder = provider.GetRequiredService<HttpMessageHandlerBuilder>();
        foreach (var action in options.HttpMessageHandlerBuilderActions)
        {
            action(builder);
        }

        var handler = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);
        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public async Task TheLinkServices_Resolve_AndTheOnlyBackgroundWorkIsTheOneLinkedOnlyLoop()
    {
        var services = EngineCompositionValidationTests.BuildFullComposition();

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.NotNull(provider.GetRequiredService<ITuvimaIdLinkService>());
        Assert.NotNull(provider.GetRequiredService<ITuvimaIdServerClient>());
        Assert.NotNull(provider.GetRequiredService<ITuvimaIdPlan>());
        Assert.NotNull(provider.GetRequiredService<ITuvimaIdSync>());
        Assert.NotNull(provider.GetRequiredService<ITuvimaIdSignInService>());
        Assert.NotNull(provider.GetRequiredService<ITuvimaIdReturnAddressService>());

        // ID-WP5: one loop for the changes feed and the plan proof. It does nothing while the server is unlinked (TuvimaIdUnlinkedGuardrailTests).
        var background = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .Where(service => service.GetType().Namespace?.Contains("TuvimaId", StringComparison.Ordinal) == true)
            .ToList();
        Assert.IsType<TuvimaIdSyncHostedService>(Assert.Single(background));
    }
}
