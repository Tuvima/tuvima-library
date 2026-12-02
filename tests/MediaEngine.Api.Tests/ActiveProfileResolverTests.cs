using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The profile a request acts as comes from the device token's authority, never from a request value. Pinned before the helper moved out
/// of the connection point (health pass WP19 close-out, D8).
/// </summary>
public sealed class ActiveProfileResolverTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_active_profile_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;

    public ActiveProfileResolverTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
    }

    [Fact]
    public async Task ARequestWithAnActiveProfile_ResolvesThatProfile()
    {
        var http = HttpContextFor(new RequestAuthority(PrincipalKind.DelegatedUserClient, true, ActiveProfileId: Profile.SeedProfileId));

        var profile = await CollectionClientEndpoints.ResolveActiveProfileAsync(http, new ProfileRepository(_database), CancellationToken.None);

        Assert.Equal(Profile.SeedProfileId, profile?.Id);
    }

    [Fact]
    public async Task ARequestWithoutAnActiveProfile_ResolvesNone()
    {
        var http = HttpContextFor(new RequestAuthority(PrincipalKind.Anonymous, false));

        var profile = await CollectionClientEndpoints.ResolveActiveProfileAsync(http, new ProfileRepository(_database), CancellationToken.None);

        Assert.Null(profile);
    }

    [Fact]
    public async Task AnActiveProfileTheLibraryDoesNotHold_ResolvesNone()
    {
        var http = HttpContextFor(new RequestAuthority(PrincipalKind.DelegatedUserClient, true, ActiveProfileId: Guid.NewGuid()));

        var profile = await CollectionClientEndpoints.ResolveActiveProfileAsync(http, new ProfileRepository(_database), CancellationToken.None);

        Assert.Null(profile);
    }

    public void Dispose()
    {
        _database.Dispose();
        using (var pool = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_databasePath}"))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }

        try { File.Delete(_databasePath); } catch (IOException) { }
    }

    private static DefaultHttpContext HttpContextFor(RequestAuthority authority) => new()
    {
        RequestServices = new ServiceCollection()
            .AddSingleton<IRequestAuthorityResolver>(new FixedAuthorityResolver(authority))
            .BuildServiceProvider(),
    };

    private sealed class FixedAuthorityResolver(RequestAuthority authority) : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(authority);
    }
}
