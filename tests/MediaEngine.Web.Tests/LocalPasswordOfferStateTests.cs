using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Navigation;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Engine offers a password or passkey of their own to a person who signed in with Tuvima ID and has only that, while the plan is ending
/// (self-hosted apps contract section 10). The Dashboard keeps what the Engine said and asks only for sign-ins a linked account opened.
/// </summary>
public sealed class LocalPasswordOfferStateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheStateKeepsWhatTheEngineSaidAboutOfferingALocalPassword(bool offer)
    {
        var state = new AccountNoticeState(new DashboardIdentityClient(new Factory(new AccountNoticesResponse([], offer))));

        Assert.False(state.LocalPasswordOffer);
        await state.EnsureLoadedAsync();

        Assert.Equal(offer, state.LocalPasswordOffer);
    }

    [Theory]
    [InlineData("Oidc", true)]
    [InlineData("Password", false)]
    [InlineData("ThisComputer", false)]
    public void OnlyALinkedAccountSignIn_IsAskedAbout(string method, bool expected)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tuvima:authentication_method", method)], "Test"));

        Assert.Equal(expected, SecureAccountPrompt.IsLinkedAccountSignIn(user));
        Assert.False(SecureAccountPrompt.IsLinkedAccountSignIn(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    private sealed class Factory(AccountNoticesResponse answer) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(answer), false) { BaseAddress = new Uri("http://engine.test") };
    }

    private sealed class Handler(AccountNoticesResponse answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(answer) });
    }
}
