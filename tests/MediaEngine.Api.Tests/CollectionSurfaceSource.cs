using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The source of the collection connection point as one surface. The routes stay in <c>CollectionEndpoints.cs</c> and its sibling
/// <c>Collection*Endpoints.cs</c> files; what each one does lives in the collection services they call (health pass WP19 file 2). Tests
/// that read source text to pin a route's behaviour read the route together with the service that now holds it.
/// </summary>
internal static class CollectionSurfaceSource
{
    public static readonly string[] EndpointFiles =
    [
        "CollectionEndpoints.cs",
        "CollectionGroupEndpoints.cs",
        "CollectionCatalogEndpoints.cs",
        "CollectionArtworkEndpoints.cs",
        "CollectionEndpointAdapters.cs",
    ];

    public static readonly string[] ServiceFiles =
    [
        "CollectionBrowseService.cs",
        "CollectionGroupDetailService.cs",
        "CollectionSystemViewService.cs",
        "CollectionContentGroupService.cs",
        "CollectionCatalogService.cs",
        "CollectionItemService.cs",
        "CollectionArtworkService.cs",
        "CollectionAuthoringService.cs",
        "CollectionManagementService.cs",
        "CollectionFieldValueService.cs",
        "CollectionStreamUrls.cs",
    ];

    /// <summary>
    /// Registers the collection services the routes ask for, for a test host that builds the route table from placeholders. A route's
    /// parameters only need to be known services for the route table to build; the services the test's routes use get their real
    /// dependencies from the host.
    /// </summary>
    public static void RegisterServices(IServiceCollection services)
    {
        AddLazily<MediaEngine.Application.Collections.CollectionBrowseService>(services);
        AddLazily<MediaEngine.Application.Collections.CollectionGroupDetailService>(services);
        AddLazily<MediaEngine.Application.Collections.CollectionSystemViewService>(services);
        AddLazily<MediaEngine.Application.Collections.CollectionContentGroupService>(services);
        AddLazily<MediaEngine.Api.Services.Collections.CollectionCatalogService>(services);
        AddLazily<MediaEngine.Api.Services.Collections.CollectionItemService>(services);
        AddLazily<MediaEngine.Api.Services.Collections.CollectionArtworkService>(services);
        AddLazily<MediaEngine.Api.Services.Collections.CollectionAuthoringService>(services);
        AddLazily<MediaEngine.Api.Services.Collections.CollectionManagementService>(services);
        AddLazily<MediaEngine.Application.Collections.CollectionFieldValueService>(services);
    }

    // Built on first use, so a test that never calls a service need not provide the dependencies of the services it does not use.
    private static void AddLazily<T>(IServiceCollection services) where T : class =>
        services.AddScoped(CreateWithPlaceholders<T>);

    // Like the other placeholder registrations in these hosts, a dependency the test did not register is null: the routes under test never reach it.
    private static T CreateWithPlaceholders<T>(IServiceProvider provider) where T : class
    {
        var constructor = typeof(T).GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .OrderByDescending(candidate => candidate.GetParameters().Length)
            .First();
        var arguments = constructor.GetParameters()
            .Select(parameter => provider.GetService(parameter.ParameterType))
            .ToArray();
        return (T)constructor.Invoke(arguments);
    }

    public static string Endpoint(string file) => Read("src/MediaEngine.Api/Endpoints/" + file);

    // The collection services moved into the Application module (health pass WP24); the ones that need the request stay in the shell.
    public static string Service(string file) =>
        File.Exists(FullPath("src/MediaEngine.Application/Collections/" + file))
            ? Read("src/MediaEngine.Application/Collections/" + file)
            : Read("src/MediaEngine.Api/Services/Collections/" + file);

    /// <summary>Every route file and every service file the collection routes were split into, as one text.</summary>
    public static string All() =>
        string.Concat(EndpointFiles.Select(Endpoint)) + string.Concat(ServiceFiles.Select(Service));

    private static string Read(string relativePath) => File.ReadAllText(FullPath(relativePath));

    private static string FullPath(string relativePath) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", relativePath));
}
