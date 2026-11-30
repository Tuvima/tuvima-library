using System.Security.Claims;
using System.Text.Json;
using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The Engine's manual-save actions, run through their real route handlers and repositories over a temp data store, publish
/// the one "MetadataHarvested" message shape the Dashboard, webhooks and plugins all read (item id, provider, changed fields).
/// </summary>
public sealed class ManualSaveEndpointPublishTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_manual_save_publish_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _db;
    private readonly SpyPublisher _published = new();
    private readonly WebApplication _app;
    private readonly RouteBuilder _routes;

    public ManualSaveEndpointPublishTests()
    {
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(_dbPath);
        _db.InitializeSchema();
        _db.RunStartupChecks();

        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new ServiceApplicationResolver());
        builder.Services.AddSingleton<IAccountAccessDecisionService>(new AdministratorDecisions());
        builder.Services.AddSingleton<MediaEngine.Domain.Contracts.IAuthorizationEvaluator>(new TestAllowAuthorizationEvaluator());
        builder.Services.AddScoped<IAuthorizationHandler, AdministratorOrApplicationHandler>();
        builder.Services.AddSingleton<IDatabaseConnection>(_db);
        builder.Services.AddScoped<CatalogueResourceAuthorizationService>();
        builder.Services.AddSingleton<IMetadataClaimRepository>(new MetadataClaimRepository(_db));
        builder.Services.AddSingleton<ICanonicalValueRepository>(new CanonicalValueRepository(_db));
        builder.Services.AddSingleton<ISystemActivityRepository>(new SystemActivityRepository(_db));
        builder.Services.AddSingleton<IWorkRepository>(new WorkRepository(_db));
        builder.Services.AddSingleton<IItemCanonicalRepository>(new ItemCanonicalRepository(_db, NullLogger<ItemCanonicalRepository>.Instance));
        builder.Services.AddSingleton<ITransactionJournal>(new TransactionJournal(_db));
        builder.Services.AddSingleton(new EditorSeriesGuard(_db, null!));
        builder.Services.AddSingleton<IFileWriteQueue, NoFileWrites>();
        builder.Services.AddSingleton<IEventPublisher>(_published);
        builder.Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        _app = builder.Build();
        _routes = new RouteBuilder(new EveryEngineServiceIsAService(_app.Services));
        _routes.MapMetadataEndpoints();
        _routes.MapItemCanonicalEndpoints();
    }

    public void Dispose()
    {
        _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _db.Dispose();
        TestTemp.DeleteDatabase(_dbPath);
    }

    [Fact]
    public async Task SavingItemPreferences_PublishesMetadataHarvested_WithTheItemIdAndChangedFields()
    {
        var itemId = AddWork();

        var status = await SendAsync("PUT", $"/library/items/{itemId:D}/preferences", itemId, new { fields = new { rating = "5" } });

        Assert.Equal(StatusCodes.Status200OK, status);
        AssertPublishedManualSave(itemId, MetadataFieldConstants.Rating);
    }

    [Fact]
    public async Task OverridingMetadata_PublishesMetadataHarvested_WithTheItemIdAndChangedFields()
    {
        var itemId = AddWork();

        var status = await SendAsync("PUT", $"/metadata/{itemId:D}/override", itemId, new { fields = new { rating = "4" } });

        Assert.Equal(StatusCodes.Status200OK, status);
        AssertPublishedManualSave(itemId, MetadataFieldConstants.Rating);
    }

    [Fact]
    public async Task LockingAClaim_PublishesMetadataHarvested_WithTheItemIdAndChangedField()
    {
        var itemId = AddWork();

        var status = await SendAsync("PATCH", "/metadata/lock-claim", null,
            new { entity_id = itemId, claim_key = "rating", chosen_value = "3" });

        Assert.Equal(StatusCodes.Status200OK, status);
        AssertPublishedManualSave(itemId, MetadataFieldConstants.Rating);
    }

    private void AssertPublishedManualSave(Guid itemId, string field)
    {
        var published = Assert.Single(_published.Messages);
        Assert.Equal(SignalREvents.MetadataHarvested, published.Name);
        var payload = Assert.IsType<MetadataHarvestedEvent>(published.Payload);
        Assert.Equal(itemId, payload.EntityId);
        Assert.Equal("user_manual", payload.ProviderName);
        Assert.Equal([field], payload.UpdatedFields, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<int> SendAsync(string method, string path, Guid? entityId, object body)
    {
        var endpoint = Assert.Single(_routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            candidate => candidate.RoutePattern.RawText is { } text
                && Matches(text, path)
                && candidate.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var scope = _app.Services.CreateAsyncScope();
        var context = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("test-principal", "service")], "test")),
            Response = { Body = new MemoryStream() },
        };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.RouteValues = new RouteValueDictionary();
        if (entityId is { } id)
        {
            context.Request.RouteValues["entityId"] = id.ToString("D");
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(bytes);
        context.Request.ContentLength = bytes.Length;
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new BodyDetection());
        context.SetEndpoint(endpoint);
        await endpoint.RequestDelegate!(context);
        return context.Response.StatusCode;
    }

    // "/library/items/{entityId:guid}/preferences" against "/library/items/<id>/preferences": same segments, ignoring the id.
    private static bool Matches(string pattern, string path)
    {
        var want = pattern.Trim('/').Split('/');
        var have = path.Trim('/').Split('/');
        return want.Length == have.Length
            && want.Zip(have).All(pair => pair.First.StartsWith('{') || string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase));
    }

    private Guid AddWork()
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var conn = _db.CreateConnection();
        conn.Execute(
            """
            INSERT INTO works (id, collection_id, media_type, work_kind) VALUES (@workId, NULL, 'TV', 'standalone');
            INSERT INTO editions (id, work_id, format_label) VALUES (@editionId, @workId, 'Edition');
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, library_id)
            VALUES (@assetId, @editionId, @hash, @path, @library);
            """,
            new
            {
                workId,
                editionId,
                assetId,
                hash = Guid.NewGuid().ToString("N"),
                path = Path.Combine(Path.GetTempPath(), "manual-save-publish", assetId.ToString("N")),
                library = Guid.NewGuid().ToString("D"),
            });
        return workId;
    }

    /// <summary>A route table of our own, so the maps can be built with <see cref="EveryEngineServiceIsAService"/> in charge.</summary>
    private sealed class RouteBuilder(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;

        public ICollection<EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
    }

    /// <summary>
    /// The route maps build every handler up front, and a service type nobody registered here would be read as a request body.
    /// Only three handlers run, so every reference type outside Contracts counts as a service and the Contracts types stay request bodies.
    /// Everything that is really resolved while a handler runs still comes from the real registrations.
    /// </summary>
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

    private sealed class ServiceApplicationResolver : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(new RequestAuthority(PrincipalKind.ServiceApplication, true, null, null, Guid.NewGuid(), ApplicationEnabled: true));
    }

    private sealed class BodyDetection : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class NoFileWrites : IFileWriteQueue
    {
        public Task EnqueueAssetAsync(Guid assetId, string trigger, CancellationToken ct = default) => Task.CompletedTask;

        public Task EnqueueAssetsAsync(IReadOnlyCollection<Guid> assetIds, string trigger, CancellationToken ct = default) => Task.CompletedTask;

        public Task EnqueueViewItemAsync(Guid localItemId, string trigger, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SpyPublisher : IEventPublisher
    {
        public List<(string Name, object Payload)> Messages { get; } = [];

        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull
        {
            Messages.Add((eventName, payload));
            return Task.CompletedTask;
        }
    }
}
