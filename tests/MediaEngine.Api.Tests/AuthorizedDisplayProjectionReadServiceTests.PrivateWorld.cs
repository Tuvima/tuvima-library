using System.Text.Json;
using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task PrivateWorldHandlerScopesReadsAndRechecksTheSourceBeforeWriting()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var restricted = Guid.NewGuid();
        var second = new Profile { Id = Guid.NewGuid(), DisplayName = "Other", Role = ProfileRole.Administrator, CreatedAt = DateTimeOffset.UtcNow };
        var child = new Profile { Id = Guid.NewGuid(), DisplayName = "Reader", Role = ProfileRole.RestrictedProfile, CreatedAt = DateTimeOffset.UtcNow };
        var library = Guid.NewGuid();
        var features = new HashSet<AccountFeatureId> { AccountFeatureId.Watch };
        await CreateHumanAsync(owner, features, new HashSet<Guid>(), true);
        var household = await new ProfileAccessRepository(_database).GetDefaultHouseholdIdAsync();
        await _accounts.CreateAccountAsync(
            new Account
            {
                Id = other,
                SignInName = "other@example.com",
                NormalizedSignInName = "OTHER@EXAMPLE.COM",
                IsEnabled = true,
                AuthorizationVersion = 1,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            },
            new TestGrant(other, second.Id, AdminEnabled: true),
            newProfile: second, householdId: household);
        await CreateHumanAsync(restricted, features, new HashSet<Guid>(), false, child);
        var film = await InsertOwnedWorkWithIdAsync(library, "Solo", "Movies");
        var adaptation = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Another version", "Movies");
        async Task<PrivateWorld?> Request(Guid account, Guid profile, Guid? title, CrewEdit? edit = null)
        {
            var context = HumanContext(account, profile);
            await using var services = new ServiceCollection()
                .AddSingleton<IDatabaseConnection>(_database)
                .AddSingleton<IRequestAuthorityResolver>(new RequestAuthorityResolver(_accounts, _applications))
                .AddSingleton(CreateResourceService(context))
                .BuildServiceProvider();
            context.RequestServices = services;
            var result = await PrivateWorldEndpoints.HandleAsync(context, title, edit, default);
            Assert.Equal("private, no-store", context.Response.Headers.CacheControl.ToString());
            return (result as IValueHttpResult)?.Value as PrivateWorld;
        }

        var author = Profile.SeedProfileId;
        var start = Assert.IsType<PrivateWorld>(await Request(owner, author, film.WorkId));
        var edit = new CrewEdit(start.Version, Guid.NewGuid(), Name: "Private marker", Vessel: "Private vessel",
            Type: "sailboat", Role: "captain", Reference: "Opening", Confirmed: true, Introduction: true);
        var saved = Assert.IsType<PrivateWorld>(await Request(owner, author, film.WorkId, edit));
        Assert.Equal(2, saved.Links.Length);
        Assert.Equal(film.AssetId, Assert.Single((await Request(owner, author, null))!.Sources!).Asset);
        Assert.Empty((await Request(other, second.Id, null))!.Sources!);
        Assert.Null(await Request(restricted, child.Id, null));
        Assert.Null(await Request(restricted, child.Id, film.WorkId));
        Assert.Null(await Request(other, second.Id, saved.Guide!.Value));
        var own = Assert.IsType<PrivateWorld>(await Request(other, second.Id, film.WorkId, edit));
        Assert.NotNull(own.Error);
        Assert.DoesNotContain("Private marker", JsonSerializer.Serialize(own), StringComparison.Ordinal);
        Assert.Empty(Assert.IsType<PrivateWorld>(await Request(owner, author, adaptation.WorkId)).Links);
        using var connection = _database.CreateConnection();
        var alternate = Guid.NewGuid();
        connection.Execute("""
            INSERT INTO media_assets (id,edition_id,library_id,content_hash,file_path_root)
            SELECT @alternate,edition_id,library_id,'alternate','synthetic-second' FROM media_assets WHERE id=@AssetId
            """, new { alternate, film.AssetId });
        var chooser = (await Request(owner, author, film.WorkId))!;
        Assert.Equal(2, chooser.Sources!.Length);
        Assert.Single(chooser.Sources, x => x.Visible);
        Assert.Empty(chooser.Links);
        Assert.Null(await Request(owner, author, film.WorkId, edit));
        var alternateView = (await Request(owner, author, alternate))!;
        Assert.Empty(alternateView.Links);
        var separate = (await Request(owner, author, alternate, edit with { Version = alternateView.Version, Operation = Guid.NewGuid() }))!;
        Assert.NotEqual(saved.Guide, separate.Guide);
        Assert.Equal(saved.Guide, (await Request(owner, author, film.AssetId))!.Guide);
        connection.Execute("UPDATE media_assets SET is_orphaned=1 WHERE id=@alternate", new { alternate });
        connection.Execute("UPDATE media_assets SET is_orphaned=1 WHERE id=@AssetId", new { film.AssetId });
        Assert.Null(await Request(owner, author, film.WorkId));
        Assert.Null(await Request(owner, author, film.WorkId, edit));
    }
}
