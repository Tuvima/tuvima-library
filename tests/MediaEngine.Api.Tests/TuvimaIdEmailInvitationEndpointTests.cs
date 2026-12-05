using System.Security.Claims;
using System.Text;
using System.Text.Json;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using World = MediaEngine.Api.Tests.UserDeletionTests.World;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Spec tuvima-id-sign-in amendments A7 and A15 through the real <c>POST /access/users</c> action over a real temporary data store: the optional email
/// invitation through Tuvima ID is checked before anything is made, the address is only ever passed on (never saved), and what Tuvima ID did is told
/// back without taking the link and code away. The Tuvima ID invitation sender is a hand-written spy.
/// </summary>
public sealed class TuvimaIdEmailInvitationEndpointTests
{
    private const string Route = "/access/users/";

    [Fact]
    public async Task AnInvitationWithTheEmailOption_StillGivesTheLinkAndCode_AndPassesTheAddressOn()
    {
        await using var world = await World.CreateAsync();
        var spy = new SpySender();
        await using var host = Host.Create(world, spy);
        var person = await NewPersonAsync(world, "Partner");

        var created = await host.PostAsync(Body("partner@example.com", person, viaTuvimaId: true, address: "partner.mail@example.com"));

        Assert.Equal(StatusCodes.Status201Created, created.Status);
        using var document = JsonDocument.Parse(created.Body);
        var invitation = document.RootElement.GetProperty("invitation");
        var code = invitation.GetProperty("code").GetString()!;
        Assert.NotEmpty(code);
        Assert.Equal(TuvimaIdInvitationOutcomes.Sent, document.RootElement.GetProperty("tuvima_id_invitation").GetProperty("outcome").GetString());
        var sent = Assert.Single(spy.Sent);
        Assert.Equal("partner.mail@example.com", sent.Email);
        Assert.Equal($"/invite/{code}", sent.ReturnPath);
        Assert.Equal(invitation.GetProperty("expires_at").GetDateTimeOffset(), sent.ExpiresAt);
    }

    [Fact]
    public async Task TheAddress_IsNeverInTheAnswer_OrInTheDataStore()
    {
        await using var world = await World.CreateAsync();
        await using var host = Host.Create(world, new SpySender());
        var person = await NewPersonAsync(world, "Partner");

        var created = await host.PostAsync(Body("partner@example.com", person, viaTuvimaId: true, address: "private.mail@example.com"));

        Assert.DoesNotContain("private.mail", created.Body, StringComparison.OrdinalIgnoreCase);
        using var connection = world.Database.CreateConnection();
        var everything = string.Join('\n', Dapper.SqlMapper.Query<string>(connection, "SELECT sign_in_name FROM accounts;"));
        Assert.DoesNotContain("private.mail", everything, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, Dapper.SqlMapper.ExecuteScalar<int>(connection, "SELECT COUNT(*) FROM account_external_logins WHERE email IS NOT NULL;"));
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("a@example.com, b@example.com")]
    [InlineData("")]
    [InlineData(null)]
    public async Task ABadAddress_IsRefusedBeforeAnythingIsMade(string? address)
    {
        await using var world = await World.CreateAsync();
        var spy = new SpySender();
        await using var host = Host.Create(world, spy);
        var person = await NewPersonAsync(world, "Partner");
        var before = await CountUsersAsync(world);

        var refused = await host.PostAsync(Body("partner@example.com", person, viaTuvimaId: true, address: address));

        Assert.Equal(StatusCodes.Status400BadRequest, refused.Status);
        Assert.Equal(before, await CountUsersAsync(world));
        Assert.Empty(spy.Sent);
    }

    [Fact]
    public async Task TheEmailOption_OnATemporaryPassword_IsRefusedBeforeAnythingIsMade()
    {
        await using var world = await World.CreateAsync();
        var spy = new SpySender();
        await using var host = Host.Create(world, spy);
        var person = await NewPersonAsync(world, "Partner");
        var before = await CountUsersAsync(world);

        var refused = await host.PostAsync(Body("partner@example.com", person, viaTuvimaId: true, address: "partner.mail@example.com", method: "temporary_password"));

        Assert.Equal(StatusCodes.Status400BadRequest, refused.Status);
        Assert.Equal(before, await CountUsersAsync(world));
        Assert.Empty(spy.Sent);
    }

    [Fact]
    public async Task WithoutTheEmailOption_NothingIsSentToTuvimaId()
    {
        await using var world = await World.CreateAsync();
        var spy = new SpySender();
        await using var host = Host.Create(world, spy);
        var person = await NewPersonAsync(world, "Partner");

        var created = await host.PostAsync(Body("partner@example.com", person, viaTuvimaId: false, address: "partner.mail@example.com"));

        Assert.Equal(StatusCodes.Status201Created, created.Status);
        using var document = JsonDocument.Parse(created.Body);
        Assert.False(document.RootElement.TryGetProperty("tuvima_id_invitation", out var emailed) && emailed.ValueKind != JsonValueKind.Null);
        Assert.Empty(spy.Sent);
    }

    [Fact]
    public async Task WhenTuvimaIdSaysNo_TheUserAndTheirLinkAndCodeAreStillMade_AndTheOutcomeIsTold()
    {
        await using var world = await World.CreateAsync();
        var spy = new SpySender { Answer = new TuvimaIdInvitationResult { Outcome = TuvimaIdInvitationOutcomes.LimitReached, RetryAfterSeconds = 90 } };
        await using var host = Host.Create(world, spy);
        var person = await NewPersonAsync(world, "Partner");

        var created = await host.PostAsync(Body("partner@example.com", person, viaTuvimaId: true, address: "partner.mail@example.com"));

        Assert.Equal(StatusCodes.Status201Created, created.Status);
        using var document = JsonDocument.Parse(created.Body);
        Assert.NotEmpty(document.RootElement.GetProperty("invitation").GetProperty("code").GetString()!);
        var emailed = document.RootElement.GetProperty("tuvima_id_invitation");
        Assert.Equal(TuvimaIdInvitationOutcomes.LimitReached, emailed.GetProperty("outcome").GetString());
        Assert.Equal(90, emailed.GetProperty("retry_after_seconds").GetInt32());
    }

    [Fact]
    public async Task WhenSendingTheEmailFailsUnexpectedly_TheUserAndTheirLinkAndCodeAreStillGiven_AsUnreachable_WithoutTheAddress()
    {
        await using var world = await World.CreateAsync();
        var spy = new SpySender { Throws = new InvalidOperationException("boom for partner.mail@example.com") };
        await using var host = Host.Create(world, spy);
        var person = await NewPersonAsync(world, "Partner");

        var created = await host.PostAsync(Body("partner@example.com", person, viaTuvimaId: true, address: "partner.mail@example.com"));

        Assert.Equal(StatusCodes.Status201Created, created.Status);
        using var document = JsonDocument.Parse(created.Body);
        Assert.NotEmpty(document.RootElement.GetProperty("invitation").GetProperty("code").GetString()!);
        var emailed = document.RootElement.GetProperty("tuvima_id_invitation");
        Assert.Equal(TuvimaIdInvitationOutcomes.Unreachable, emailed.GetProperty("outcome").GetString());
        Assert.DoesNotContain("partner.mail", created.Body, StringComparison.OrdinalIgnoreCase);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------------------

    private static async Task<Guid> NewPersonAsync(World world, string name)
    {
        var home = (await world.Households.GetForAccountAsync(world.ServerAdminAccount.Id))!;
        var person = await world.Mutations.AddHouseholdPersonAsync(world.ServerAdmin, new AddHouseholdPersonCommand(home.Id, name, null, false, null));
        return person.Id;
    }

    private static async Task<int> CountUsersAsync(World world) =>
        (await world.Mutations.ListUsersAsync(world.ServerAdmin)).Count;

    private static string Body(string signInName, Guid profileId, bool viaTuvimaId, string? address, string method = "invitation") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["sign_in_name"] = signInName,
            ["method"] = method,
            ["profile_id"] = profileId,
            ["temporary_password"] = method == "temporary_password" ? "a long temporary password" : null,
            ["email_invitation_through_tuvima_id"] = viaTuvimaId,
            ["invitation_email"] = address,
        });

    private sealed class SpySender : ITuvimaIdEmailInvitations
    {
        public List<(string Email, string ReturnPath, DateTimeOffset ExpiresAt)> Sent { get; } = [];

        public TuvimaIdInvitationResult? Answer { get; set; }

        public Exception? Throws { get; set; }

        public Task<TuvimaIdInvitationResult> SendAsync(string email, string returnPath, DateTimeOffset expiresAt, CancellationToken ct = default)
        {
            Sent.Add((email, returnPath, expiresAt));
            if (Throws is not null)
            {
                throw Throws;
            }

            return Task.FromResult(Answer ?? new TuvimaIdInvitationResult
            {
                Outcome = TuvimaIdInvitationOutcomes.Sent,
                MaskedEmail = TuvimaIdEmailInvitations.MaskEmail(email),
                ExpiresAt = expiresAt,
            });
        }
    }

    /// <summary>Calls the mapped <c>POST /access/users</c> action directly, as the framework would, with the world's services answering.</summary>
    private sealed class Host : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly RouteEndpoint _endpoint;

        private Host(WebApplication app)
        {
            _app = app;
            _endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(), candidate =>
                candidate.RoutePattern.RawText == Route && candidate.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains("POST"));
        }

        public static Host Create(World world, ITuvimaIdEmailInvitations sender)
        {
            var builder = WebApplication.CreateBuilder();
            AccountEndpointContractTests.AddEndpointServices(builder.Services);
            builder.Services.AddSingleton<IRequestAuthorityResolver>(new FixedResolver(world.ServerAdmin));
            builder.Services.AddSingleton(world.Mutations);
            builder.Services.AddSingleton(world.Management);
            builder.Services.AddSingleton<IAccountAccessMutationService>(world.Mutations);
            builder.Services.AddSingleton<IConfigurationLoader>(world.Configuration);
            builder.Services.AddSingleton(new RecentSignInGuard(null!));
            builder.Services.AddSingleton<IProfileRepository>(world.Profiles);
            builder.Services.AddSingleton<IAccountRepository>(world.Accounts);
            builder.Services.AddSingleton<IIdentityRepository>(world.Identities);
            builder.Services.AddSingleton<IHouseholdRepository>(world.Households);
            builder.Services.AddSingleton<IProfileAccessRepository>(world.Access);
            builder.Services.AddSingleton<IHouseholdLibraryAccessRepository>(new TestLibraryVisibility.NoHouseholdLibraries());
            builder.Services.AddSingleton(sender);
            builder.Services.AddSingleton<MediaEngine.Api.Services.Security.SecureAccountGate>();
            var app = builder.Build();
            app.MapAccountEndpoints();
            return new Host(app);
        }

        public async Task<(int Status, string Body)> PostAsync(string body)
        {
            using var scope = _app.Services.CreateScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = "POST";
            context.Request.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
            context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new BodyPresent());
            context.User = new ClaimsPrincipal(new ClaimsIdentity("test"));
            using var response = new MemoryStream();
            context.Response.Body = response;
            await _endpoint.RequestDelegate!(context);
            return (context.Response.StatusCode, Encoding.UTF8.GetString(response.ToArray()));
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private sealed class BodyPresent : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class FixedResolver(RequestAuthority authority) : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) => ValueTask.FromResult(authority);
    }
}
