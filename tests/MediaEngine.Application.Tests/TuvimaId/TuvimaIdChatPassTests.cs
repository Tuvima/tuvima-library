using System.Text;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Spec watch-together-v4 D28, contract 4.1, 4.4 and 14.4: the chat pass. A sign-in adds <c>rooms</c> to its scope only when the caller asks, receives the
/// pass in the token answer, hands it on in memory and keeps nothing; when Tuvima ID would not take <c>rooms</c> the same sign-in is begun once more
/// without it, so an ordinary sign-in never breaks over chat.
/// </summary>
public sealed class TuvimaIdChatPassTests : IDisposable
{
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private FakeTuvimaId Fake => _world.Fake;

    private static TuvimaIdSignInStart Start(bool chat, string purpose = "sign_in") =>
        new(purpose, TuvimaIdWorld.HomeOrigin, "/read", "Sam", null, null, RequestChatPass: chat);

    private async Task<BeginTuvimaIdSignInResponse> BeginAsync(TuvimaIdSignInService service, bool chat)
    {
        if (!Fake.HasServers)
        {
            await _world.LinkAsync();
        }

        var begun = await service.BeginAsync(Start(chat));
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, begun.Outcome);
        return begun;
    }

    private async Task<TuvimaIdSignInCompletion> BrowserAsync(TuvimaIdSignInService service, BeginTuvimaIdSignInResponse begun)
    {
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", null, Mfa: false));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        return await service.CompleteAsync(query["state"] ?? string.Empty, query["code"], query["error"], begun.BrowserBinding!);
    }

    private TuvimaIdSignInService ServiceWith(CapturingLogger<TuvimaIdSignInService> logger) =>
        new(new HandlerHttpClientFactory(_world.Network), _world.Configuration, _world.Discovery, _world.Store, _world.ServerClientImpl, _world.ReturnAddresses, _world.Clock, logger);

    [Fact]
    public async Task TheScope_HoldsRooms_OnlyWhenTheCallerAsksForChat()
    {
        await BeginAsync(_world.SignIn, chat: false);
        await BeginAsync(_world.SignIn, chat: true);

        Assert.Equal(["openid profile", "openid profile rooms"], Fake.PushedRequests.Select(pushed => pushed["scope"]).ToArray());
    }

    [Fact]
    public async Task ASignInThatAskedForChat_HandsTheChatPassOn_WithItsOwnExpiry_AndStillSignsThePersonIn()
    {
        var begun = await BeginAsync(_world.SignIn, chat: true);

        var completed = await BrowserAsync(_world.SignIn, begun);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
        Assert.NotNull(completed.Verified);
        Assert.Equal(Fake.LastIssuedChatPass, completed.ChatPass!.Pass);
        Assert.Equal(_world.Clock.GetUtcNow().AddHours(6), completed.ChatPass.ExpiresAt);
    }

    [Fact]
    public async Task ASignInThatAskedForNoChat_GetsNoPass_AndTheOrdinaryTokenIsStillIgnored()
    {
        var begun = await BeginAsync(_world.SignIn, chat: false);

        var completed = await BrowserAsync(_world.SignIn, begun);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
        Assert.Null(completed.ChatPass);
    }

    [Fact]
    public async Task AnAccessTokenWhoseScopeDoesNotNameRooms_IsNoChatPass()
    {
        Fake.ChatPassWithoutRoomsScope = true;
        var begun = await BeginAsync(_world.SignIn, chat: true);

        var completed = await BrowserAsync(_world.SignIn, begun);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
        Assert.Null(completed.ChatPass);
    }

    [Fact]
    public async Task WhenTuvimaIdGrantsNoPass_TheSignInStillSucceeds_WithoutOne()
    {
        Fake.WithholdChatPass = true;
        var begun = await BeginAsync(_world.SignIn, chat: true);

        var completed = await BrowserAsync(_world.SignIn, begun);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
        Assert.Null(completed.ChatPass);
    }

    [Fact]
    public async Task WhenTuvimaIdAnswersConsentRequiredForRooms_TheSignInIsBegunOnceMoreWithoutRooms_AndThenSucceeds()
    {
        Fake.RefuseRoomsConsent = true;
        var begun = await BeginAsync(_world.SignIn, chat: true);

        var first = await BrowserAsync(_world.SignIn, begun);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.RetryWithoutChat, first.Outcome);
        Assert.Null(first.Verified);
        Assert.Equal(["openid profile rooms", "openid profile"], Fake.PushedRequests.Select(pushed => pushed["scope"]).ToArray());
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, first.Retry!.Outcome);

        var second = await BrowserAsync(_world.SignIn, first.Retry);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, second.Outcome);
        Assert.Equal("/read", second.Verified!.ReturnPath);
        Assert.Null(second.ChatPass);
    }

    [Fact]
    public async Task TheRetryWithoutRooms_HappensOnlyOnce_SoARefusalTheSecondTimeEndsAsDenied()
    {
        Fake.RefuseSignIn = true;
        var begun = await BeginAsync(_world.SignIn, chat: true);

        var first = await BrowserAsync(_world.SignIn, begun);
        var second = await BrowserAsync(_world.SignIn, first.Retry!);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.RetryWithoutChat, first.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Denied, second.Outcome);
        Assert.Equal(2, Fake.PushedRequests.Count);
    }

    [Fact]
    public async Task ASignInThatAskedForNoChat_IsNeverRetried_WhenTuvimaIdRefuses()
    {
        Fake.RefuseSignIn = true;
        var begun = await BeginAsync(_world.SignIn, chat: false);

        var completed = await BrowserAsync(_world.SignIn, begun);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Denied, completed.Outcome);
        Assert.Single(Fake.PushedRequests);
    }

    [Fact]
    public async Task TheChatPass_IsNeverWrittenToAnyFile_NeverLogged_AndHidesItselfWhenPrinted()
    {
        var logger = new CapturingLogger<TuvimaIdSignInService>();
        var service = ServiceWith(logger);
        var begun = await BeginAsync(service, chat: true);

        var completed = await BrowserAsync(service, begun);

        var pass = Fake.LastIssuedChatPass!;
        Assert.Equal(pass, completed.ChatPass!.Pass);
        Assert.DoesNotContain(logger.Messages, message => message.Contains(pass, StringComparison.Ordinal));
        Assert.DoesNotContain(pass, completed.ChatPass.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(pass, completed.ToString(), StringComparison.Ordinal);
        foreach (var file in Directory.EnumerateFiles(_world.Root, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            Assert.DoesNotContain(pass, reader.ReadToEnd(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheChatPass_IsNeverPartOfTheBrowserAddressOrThePushedRequest()
    {
        var begun = await BeginAsync(_world.SignIn, chat: true);
        await BrowserAsync(_world.SignIn, begun);

        var pass = Fake.LastIssuedChatPass!;
        Assert.DoesNotContain(pass, begun.AuthorizationUrl!, StringComparison.Ordinal);
        Assert.DoesNotContain(Fake.PushedRequests, pushed => pushed.Values.Any(value => value.Contains(pass, StringComparison.Ordinal)));
    }
}
