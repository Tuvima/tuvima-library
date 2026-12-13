using MediaEngine.Api.Http;
using MediaEngine.Domain.Configuration;

namespace MediaEngine.Api.Endpoints;

internal sealed class ManagedPluginFilter : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        => context.HttpContext.Request.RouteValues["pluginId"] is string id && BundledProviderPlugins.IsManaged(id)
            ? ValueTask.FromResult<object?>(ApiErrors.NotFound("Metadata services are managed by the Engine."))
            : next(context);
}
