using MediaEngine.Api.DependencyInjection;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MediaEngine.Api.Tests;

/// <summary>Built-in HTTPS and router door spec D2/D5: only an administrator (or an application with network write access) may look at or open the door.</summary>
public sealed class RouterDoorRouteTests
{
    [Theory]
    [InlineData("/network/door", "GET")]
    [InlineData("/network/door/open", "POST")]
    [InlineData("/network/door/check", "POST")]
    [InlineData("/network/door/port", "POST")]
    public async Task EveryDoorRoute_NeedsAnAdministratorOrAnApplicationWithNetworkConfigWrite(string pattern, string method)
    {
        await using var app = BuildRouteApplication();
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();

        var route = Assert.Single(routes, r => r.RoutePattern.RawText == pattern);
        Assert.Contains(method, route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        var requirements = route.Metadata.OfType<AuthorizationPolicy>().SelectMany(policy => policy.Requirements);
        Assert.Contains(requirements, requirement => requirement is AdministratorOrApplicationRequirement { Permission: var permission }
            && permission == ApplicationPermissionIds.NetworkConfigWrite);
        Assert.Contains(requirements, requirement => requirement is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);
    }

    private static WebApplication BuildRouteApplication()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddAuthorization();
        builder.Services.AddTuvimaNetworking();
        builder.Services.AddSingleton<MediaEngine.Domain.Contracts.IConfigurationLoader>(_ =>
            throw new InvalidOperationException("Reading the route table must not resolve configuration."));
        builder.Services.AddSingleton<MediaEngine.Api.Services.Security.RecentSignInGuard>(_ =>
            throw new InvalidOperationException("Reading the route table must not resolve the sign-in guard."));
        builder.Services.AddSingleton<MediaEngine.Api.Services.Security.SecureAccountGate>();
        var app = builder.Build();
        app.MapNetworkEndpoints();
        return app;
    }
}
