using System.Security.Claims;
using System.Text;
using System.Text.Json;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.EditSession;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tuvima.Wikidata;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Runs the metadata Engine actions through their real route handlers over a real temp data store, with hand-written spies for the
/// outside world (providers, the hydration pipeline, picture downloads, export). Every handler is reached by its route text, so the same
/// tests hold wherever the handler's logic lives. Any Engine service class that nothing registered is built from what is registered,
/// so a service that moves out of the route file needs no change here.
/// </summary>
internal sealed class MetadataEndpointHost : IDisposable
{
    public const string MetadataPrefix = "/metadata";

    private readonly WebApplication _app;
    private readonly RouteBuilder _routes;
    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"tuvima_metadata_config_{Guid.NewGuid():N}");
    private readonly string _libraryRoot = Path.Combine(Path.GetTempPath(), $"tuvima_metadata_library_{Guid.NewGuid():N}");

    public MetadataEndpointHost()
    {
        World = new EditorHeaderTestWorld("Dune");
        Directory.CreateDirectory(_configDir);
        Directory.CreateDirectory(_libraryRoot);
        var db = World.Database;

        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new ServiceApplicationResolver());
        builder.Services.AddSingleton<IAccountAccessDecisionService>(new AdministratorDecisions());
        builder.Services.AddSingleton<IAuthorizationEvaluator>(Evaluator);
        builder.Services.AddScoped<CatalogueResourceAuthorizationService>();
        builder.Services.AddSingleton<IDatabaseConnection>(db);
        builder.Services.AddSingleton<IMetadataClaimRepository>(new MetadataClaimRepository(db));
        builder.Services.AddSingleton<ICanonicalValueRepository>(new CanonicalValueRepository(db));
        builder.Services.AddSingleton<ICanonicalValueArrayRepository>(new CanonicalValueArrayRepository(db));
        builder.Services.AddSingleton<IPersonRepository>(new PersonRepository(db));
        builder.Services.AddSingleton<ILibraryItemRepository>(new LibraryItemRepository(db));
        builder.Services.AddSingleton<IMetadataEditorRepository>(new MetadataEditorRepository(db));
        builder.Services.AddSingleton<IEntityAssetRepository>(new EntityAssetRepository(db));
        builder.Services.AddSingleton<IMediaAssetRepository>(new MediaAssetRepository(db));
        builder.Services.AddSingleton<IWorkRepository>(new WorkRepository(db));
        builder.Services.AddSingleton<ISystemActivityRepository>(new SystemActivityRepository(db));
        builder.Services.AddSingleton<ISearchResultsCacheRepository>(new SearchResultsCacheRepository(db));
        builder.Services.AddSingleton<ITransactionJournal>(new TransactionJournal(db));
        builder.Services.AddSingleton<IWorkDetailReadService>(new WorkDetailReadService(db));
        builder.Services.AddSingleton(World.Header());
        builder.Services.AddSingleton(new EditorProviderNames(() => []));
        builder.Services.AddSingleton<IEventPublisher>(Published);
        builder.Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        builder.Services.AddSingleton<IConfigurationLoader>(new ConfigurationDirectoryLoader(_configDir));
        builder.Services.AddSingleton(new MediaEngine.Domain.Services.AssetPathService(_libraryRoot));
        builder.Services.AddSingleton<IHttpClientFactory>(new StubHttpClientFactory(this));
        builder.Services.AddSingleton<IAssetExportService>(Exports);
        builder.Services.AddSingleton<IHydrationPipelineService>(Hydration);
        builder.Services.AddSingleton<IImageEnrichmentService>(Images);
        builder.Services.AddSingleton<IEnumerable<IExternalMetadataProvider>>(Providers);
        var assetPaths = new MediaEngine.Domain.Services.AssetPathService(_libraryRoot);
        builder.Services.AddSingleton(new MediaEngine.Providers.Workers.CoverArtWorker(
            new MediaAssetRepository(db), new CanonicalValueRepository(db), new WorkRepository(db), new ImageCacheRepository(db),
            new StubHttpClientFactory(this), assetPaths, NullLogger<MediaEngine.Providers.Workers.CoverArtWorker>.Instance,
            Exports, null, new EntityAssetRepository(db), Published));
        _app = builder.Build();
        _routes = new RouteBuilder(new EveryEngineServiceIsAService(_app.Services));
        _routes.MapMetadataEndpoints();
    }

    public EditorHeaderTestWorld World { get; }

    public DatabaseConnection Database => World.Database;

    public SpyPublisher Published { get; } = new();

    public ToggleEvaluator Evaluator { get; } = new();

    public List<IExternalMetadataProvider> Providers { get; } = [];

    public SpyHydration Hydration { get; } = new();

    public SpyImages Images { get; } = new();

    public SpyAssetExport Exports { get; } = new();

    /// <summary>What the picture download answers; set it before the request.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Download { get; set; } =
        _ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);

    public List<string> Downloaded { get; } = [];

    /// <summary>The Wikidata client the aliases action receives; by default one that cannot reach Wikidata.</summary>
    public WikidataReconciler Reconciler { get; set; } = new(
        new HttpClient(new OfflineHandler()), new WikidataReconcilerOptions { UserAgent = "Tuvima-Tests/1.0", MaxLag = 0, MaxRetries = 0 });

    /// <summary>The folder every uploaded picture is saved under.</summary>
    public string LibraryRoot => _libraryRoot;

    public Task<HostResponse> GetAsync(string pattern, object? route = null, string? query = null) =>
        SendAsync("GET", pattern, route, query: query);

    public Task<HostResponse> SendAsync(
        string method, string pattern, object? route = null, object? json = null, IFormFile? file = null, bool multipart = false, string? query = null)
    {
        var endpoint = Assert.Single(_routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            candidate => string.Equals(candidate.RoutePattern.RawText, pattern, StringComparison.Ordinal)
                && candidate.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        return RunAsync(endpoint, method, pattern, route, json, file, multipart, query);
    }

    private async Task<HostResponse> RunAsync(
        RouteEndpoint endpoint, string method, string pattern, object? route, object? json, IFormFile? file, bool multipart, string? query)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var context = new DefaultHttpContext
        {
            RequestServices = new AutoWiredServices(scope.ServiceProvider, Reconciler),
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("test-principal", "service")], "test")),
            Response = { Body = new MemoryStream() },
        };
        context.Request.Method = method;
        context.Request.Path = pattern;
        context.Request.RouteValues = new RouteValueDictionary();
        if (route is not null)
        {
            foreach (var property in route.GetType().GetProperties())
            {
                context.Request.RouteValues[property.Name] = property.GetValue(route) switch
                {
                    Guid id => id.ToString("D"),
                    var value => value?.ToString(),
                };
            }
        }

        if (query is not null)
        {
            context.Request.QueryString = new QueryString(query);
        }

        if (multipart)
        {
            context.Request.ContentType = "multipart/form-data; boundary=tuvima-test";
            context.Request.Form = new FormCollection([], file is null ? new FormFileCollection() : new FormFileCollection { file });
        }
        else if (json is not null)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(json);
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection());
        }

        context.SetEndpoint(endpoint);
        await endpoint.RequestDelegate!(context);
        context.Response.Body.Position = 0;
        var text = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        return new HostResponse(context.Response.StatusCode, text);
    }

    public static IFormFile Upload(byte[] bytes, string contentType, long? lengthOverride = null) =>
        new FormFile(new MemoryStream(bytes), 0, lengthOverride ?? bytes.Length, "file", "picture")
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType,
        };

    /// <summary>The smallest picture the renditions step can read.</summary>
    public static byte[] TinyPng() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==");

    /// <summary>A book with one file in a library the request may see; its work id answers to the editor's launch.</summary>
    public (Guid WorkId, Guid AssetId) AddBook(string title = "Dune")
    {
        var workId = World.Work("Books", "standalone", title);
        var assetId = AddFile(workId, "dune.epub");
        return (workId, assetId);
    }

    /// <summary>Adds the work's file under the title's folder, in a library whose id the resource check can read.</summary>
    public Guid AddFile(Guid workId, string relativePath)
    {
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = Database.CreateConnection();
        Dapper.SqlMapper.Execute(
            connection,
            """
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, presented_at, library_id)
            VALUES (@assetId, @editionId, @hash, @path, CURRENT_TIMESTAMP, @library);
            """,
            new
            {
                editionId,
                workId,
                assetId,
                hash = Guid.NewGuid().ToString("N"),
                path = Path.Combine(World.TitleFolder, relativePath),
                library = Guid.NewGuid().ToString("D"),
            });
        return assetId;
    }

    public void Dispose()
    {
        _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        World.Dispose();
        TryDelete(_configDir);
        TryDelete(_libraryRoot);
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException)
        {
            // A temp folder another process still holds is left for the system to clean up.
        }
    }

    internal sealed record HostResponse(int Status, string Body)
    {
        public JsonDocument Json() => JsonDocument.Parse(Body);

        public string? Detail => Status >= 400 && Body.Length > 0 ? Json().RootElement.GetProperty("detail").GetString() : null;
    }

    private sealed class RouteBuilder(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;

        public ICollection<EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
    }

    /// <summary>Every reference type outside Contracts counts as a service when the maps are built; the Contracts types stay request bodies.</summary>
    private sealed class EveryEngineServiceIsAService(IServiceProvider inner) : IServiceProvider, IServiceProviderIsService
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IServiceProviderIsService) ? this : inner.GetService(serviceType);

        public bool IsService(Type serviceType) =>
            serviceType.Assembly != typeof(MetadataHarvestedEvent).Assembly
            && !serviceType.IsValueType
            && !serviceType.IsArray
            && serviceType != typeof(string);
    }

    /// <summary>
    /// What a handler asks for while it runs: the registered services first; then an Engine service class built from them; the outside
    /// clients some actions list but the covered paths never touch are empty shells.
    /// </summary>
    private sealed class AutoWiredServices(IServiceProvider inner, WikidataReconciler reconciler) : IServiceProvider
    {
        private readonly Dictionary<Type, object> _built = [];

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(WikidataReconciler))
            {
                return reconciler;
            }

            var registered = inner.GetService(serviceType);
            if (registered is not null)
            {
                return registered;
            }

            if (_built.TryGetValue(serviceType, out var existing))
            {
                return existing;
            }

            if (!serviceType.IsClass || serviceType.IsAbstract)
            {
                return null;
            }

            var ns = serviceType.Namespace ?? string.Empty;
            object? built = null;
            if (ns.StartsWith("MediaEngine.Api.", StringComparison.Ordinal) || ns.StartsWith("MediaEngine.Application.Metadata", StringComparison.Ordinal))
            {
                built = ActivatorUtilities.CreateInstance(this, serviceType);
            }
            else if (serviceType.Name is "ProviderApiClient" or "ImageEnrichmentService")
            {
                built = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(serviceType);
            }

            if (built is not null)
            {
                _built[serviceType] = built;
            }

            return built;
        }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }

    private sealed class ServiceApplicationResolver : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(new RequestAuthority(PrincipalKind.ServiceApplication, true, null, null, Guid.NewGuid(), ApplicationEnabled: true));
    }

    private sealed class BodyDetection : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    internal sealed class ToggleEvaluator : IAuthorizationEvaluator
    {
        public bool Allow { get; set; } = true;

        /// <summary>
        /// When set, only this many checks (counted from the moment it is set) are allowed and every later one is refused, so a test can pass the
        /// route's own entry check and refuse a later check the action makes itself.
        /// </summary>
        public int? AllowOnlyTheFirst
        {
            get => _allowOnlyTheFirst;
            set
            {
                _allowOnlyTheFirst = value;
                Calls = 0;
            }
        }

        private int? _allowOnlyTheFirst;

        public int Calls { get; private set; }

        public ValueTask<AuthorizationDecision> EvaluateAsync(
            RequestAuthority authority, AuthorizationRequirement requirement, ResourceAuthorizationContext? resource,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            var allowed = Allow && (AllowOnlyTheFirst is not { } first || Calls <= first);
            return ValueTask.FromResult(allowed ? AuthorizationDecision.Allow() : AuthorizationDecision.Deny(AuthorizationDenialReason.DisabledPrincipal));
        }
    }

    internal sealed class SpyPublisher : IEventPublisher
    {
        public List<(string Name, object Payload)> Messages { get; } = [];

        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull
        {
            Messages.Add((eventName, payload));
            return Task.CompletedTask;
        }
    }

    internal sealed class SpyAssetExport : IAssetExportService
    {
        public List<string> Calls { get; } = [];

        public Task ReconcileArtworkAsync(string entityId, string entityType, string assetType, CancellationToken ct = default, bool replaceExistingFile = false)
        {
            Calls.Add($"reconcile {entityType} {entityId} {assetType}");
            return Task.CompletedTask;
        }

        public Task ClearArtworkExportAsync(string entityId, string entityType, string assetType, CancellationToken ct = default)
        {
            Calls.Add($"clear {entityType} {entityId} {assetType}");
            return Task.CompletedTask;
        }
    }

    internal sealed class SpyHydration : IHydrationPipelineService
    {
        public HarvestRequest? Request { get; private set; }

        public Func<HydrationResult> Result { get; set; } = () => new HydrationResult();

        public ValueTask<Guid> EnqueueAsync(HarvestRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HydrationResult> RunSynchronousAsync(HarvestRequest request, CancellationToken ct = default)
        {
            Request = request;
            return Task.FromResult(Result());
        }
    }

    internal sealed class SpyImages : IImageEnrichmentService
    {
        public List<(Guid AssetId, string? Qid)> Refreshed { get; } = [];

        public ImageEnrichmentResult Result { get; set; } = new();

        public Task<ImageEnrichmentResult> EnrichWorkImagesAsync(Guid assetId, string? workQid, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ImageEnrichmentResult> RefreshWorkImagesAsync(Guid assetId, string? workQid, CancellationToken ct = default)
        {
            Refreshed.Add((assetId, workQid));
            return Task.FromResult(Result);
        }
    }

    internal sealed class StubProvider(string name, Guid? id = null) : IExternalMetadataProvider
    {
        public string Name { get; } = name;

        public ProviderDomain Domain => ProviderDomain.Universal;

        public IReadOnlyList<string> CapabilityTags => [];

        public Guid ProviderId { get; } = id ?? Guid.NewGuid();

        public Func<MediaEngine.Domain.Enums.MediaType, bool> Handles { get; set; } = _ => true;

        public Func<ProviderLookupRequest, int, IReadOnlyList<SearchResultItem>> Results { get; set; } = (_, _) => [];

        public List<(ProviderLookupRequest Request, int Limit)> Searches { get; } = [];

        public bool CanHandle(MediaEngine.Domain.Enums.MediaType mediaType) => Handles(mediaType);

        public bool CanHandle(MediaEngine.Domain.Enums.EntityType entityType) => true;

        public Task<IReadOnlyList<ProviderClaim>> FetchAsync(ProviderLookupRequest request, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProviderClaim>>([]);

        public Task<IReadOnlyList<SearchResultItem>> SearchAsync(ProviderLookupRequest request, int limit = 25, CancellationToken ct = default)
        {
            Searches.Add((request, limit));
            return Task.FromResult(Results(request, limit));
        }
    }

    private sealed class StubHttpClientFactory(MetadataEndpointHost host) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(host), disposeHandler: true);

        private sealed class Handler(MetadataEndpointHost host) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                host.Downloaded.Add(request.RequestUri!.ToString());
                return Task.FromResult(host.Download(request));
            }
        }
    }
}
