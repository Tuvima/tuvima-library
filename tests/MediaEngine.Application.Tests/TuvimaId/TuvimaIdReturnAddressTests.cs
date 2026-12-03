using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>Spec tuvima-id-sign-in A6 and contract 3.2: the server's own home-network return addresses, registered when linking and updated when they change.</summary>
public sealed class TuvimaIdReturnAddressTests : IDisposable
{
    private const string Callback = "/auth/tuvima/callback";
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Theory]
    [InlineData("https://k7x2m9q4tz.library.tuvima.app/auth/tuvima/callback")]
    [InlineData("https://anything.example.com:8443/auth/tuvima/callback")]
    [InlineData("http://localhost:5016/auth/tuvima/callback")]
    [InlineData("http://127.0.0.1:5016/auth/tuvima/callback")]
    [InlineData("http://10.1.2.3:5016/auth/tuvima/callback")]
    [InlineData("http://172.16.0.9:5016/auth/tuvima/callback")]
    [InlineData("http://192.168.1.20:5016/auth/tuvima/callback")]
    [InlineData("http://library.local:5016/auth/tuvima/callback")]
    [InlineData("http://nas.lan/auth/tuvima/callback")]
    [InlineData("http://library.home.arpa:5016/auth/tuvima/callback")]
    public void AReturnAddress_FollowingEveryRule_IsAccepted(string address)
    {
        Assert.NotNull(TuvimaIdReturnAddressRules.Normalize(address));
        Assert.True(FakeTuvimaId.IsAcceptableReturnAddress(address), "The fake's own copy of the contract rule must agree.");
    }

    [Theory]
    [InlineData("http://example.com/auth/tuvima/callback")]
    [InlineData("http://8.8.8.8:5016/auth/tuvima/callback")]
    [InlineData("http://172.32.0.1:5016/auth/tuvima/callback")]
    [InlineData("http://192.169.1.1:5016/auth/tuvima/callback")]
    [InlineData("http://evil.local.example.com/auth/tuvima/callback")]
    [InlineData("ftp://library.local/auth/tuvima/callback")]
    [InlineData("https://library.example.com/auth/tuvima/callback?x=1")]
    [InlineData("https://library.example.com/auth/tuvima/callback#frag")]
    [InlineData("https://user:pw@library.example.com/auth/tuvima/callback")]
    [InlineData("https://library.example.com/other/callback")]
    [InlineData("https://library.example.com/auth/tuvima/callback/")]
    [InlineData("https://library.example.com")]
    [InlineData("not an address")]
    [InlineData("")]
    public void AReturnAddress_BreakingARule_IsRefused(string address)
    {
        Assert.Null(TuvimaIdReturnAddressRules.Normalize(address));
        Assert.False(FakeTuvimaId.IsAcceptableReturnAddress(address));
    }

    [Fact]
    public void AReturnAddress_LongerThan300Characters_IsRefused()
    {
        var address = "https://" + new string('a', 280) + ".example.com" + Callback;

        Assert.True(address.Length > 300);
        Assert.Null(TuvimaIdReturnAddressRules.Normalize(address));
    }

    [Fact]
    public void ChoosingAddresses_KeepsTheFirstFiveValidOnes_OnceEach_InOrder()
    {
        var origins = new[]
        {
            "http://a.local:5016", "http://a.local:5016", "http://example.com", "http://b.local:5016", "https://c.example.com",
            "http://192.168.1.2:5016", "http://10.0.0.4:5016", "http://192.168.1.9:5016",
        };

        var chosen = TuvimaIdReturnAddressRules.Choose(origins);

        Assert.Equal(
            [
                "http://a.local:5016" + Callback, "http://b.local:5016" + Callback, "https://c.example.com" + Callback,
                "http://192.168.1.2:5016" + Callback, "http://10.0.0.4:5016" + Callback,
            ],
            chosen);
    }

    [Fact]
    public async Task Linking_RegistersTheServersHomeNetworkAddresses_WithTuvimaId()
    {
        _world.AddressSource.Origins.Clear();
        _world.AddressSource.Origins.AddRange(["http://library.local:5016", "http://192.168.1.20:5016"]);

        var linked = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.Linked, linked.Outcome);
        Assert.Equal(
            ["http://library.local:5016" + Callback, "http://192.168.1.20:5016" + Callback],
            _world.Fake.RedirectUrisOf(_world.Fake.LastRegisteredClientId!));
    }

    [Fact]
    public async Task Linking_WithNoKnownAddress_LeavesTheFieldOut_AndStillLinks()
    {
        _world.AddressSource.Origins.Clear();

        var linked = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.Linked, linked.Outcome);
        Assert.Empty(_world.Fake.RedirectUrisOf(_world.Fake.LastRegisteredClientId!));
    }

    [Fact]
    public async Task WhenAddressesChange_TuvimaIdIsUpdatedOnce_AndNotAgainWhileTheyStay()
    {
        await _world.LinkAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;
        _world.AddressSource.Origins.Add("http://192.168.1.77:5016");

        var first = await _world.ReturnAddresses.SyncAsync();
        var requestsAfterFirst = _world.Fake.Requests.Count;
        var second = await _world.ReturnAddresses.SyncAsync();

        Assert.Equal(TuvimaIdReturnAddressOutcome.Updated, first.Outcome);
        Assert.Equal(["http://library.local:5016" + Callback, "http://192.168.1.77:5016" + Callback], _world.Fake.RedirectUrisOf(clientId));
        Assert.Single(_world.Fake.Requests, request => request.Method == "PATCH");
        Assert.Equal(TuvimaIdReturnAddressOutcome.Unchanged, second.Outcome);
        Assert.Equal(requestsAfterFirst, _world.Fake.Requests.Count);
    }

    [Fact]
    public async Task AfterARestart_AListThatAlreadyMatches_IsReadOnce_AndNothingIsSent()
    {
        await _world.LinkAsync();
        var restarted = new TuvimaIdReturnAddressService(
            _world.AddressSource, _world.RestartedClient(), _world.Store, Microsoft.Extensions.Logging.Abstractions.NullLogger<TuvimaIdReturnAddressService>.Instance);

        var result = await restarted.SyncAsync();

        Assert.Equal(TuvimaIdReturnAddressOutcome.Unchanged, result.Outcome);
        Assert.DoesNotContain(_world.Fake.Requests, request => request.Method == "PATCH");
    }

    [Fact]
    public async Task TheFixedHiddenAddressTuvimaIdListsBesideOurs_IsNotOursToChange()
    {
        await _world.LinkAsync();
        var record = await _world.Repository.GetAsync();
        _world.Fake.Requests.Clear();
        var withFixed = new TestReturnAddressSource();
        withFixed.Origins.AddRange(_world.AddressSource.Origins);
        // The hidden name is never typed anywhere in Library; this stands in for what Tuvima ID adds on its own.
        _world.Fake.AddFixedAddress(_world.Fake.LastRegisteredClientId!, $"https://{record!.Hostname}{Callback}");
        var service = new TuvimaIdReturnAddressService(withFixed, _world.RestartedClient(), _world.Store, Microsoft.Extensions.Logging.Abstractions.NullLogger<TuvimaIdReturnAddressService>.Instance);

        var result = await service.SyncAsync();

        Assert.Equal(TuvimaIdReturnAddressOutcome.Unchanged, result.Outcome);
        Assert.DoesNotContain(_world.Fake.Requests, request => request.Method == "PATCH");
    }

    [Fact]
    public async Task ABrowserAddressThatIsNotAHomeAddress_IsNotRegistered_AndNothingIsInvented()
    {
        await _world.LinkAsync();

        var choice = await _world.ReturnAddresses.ChooseAsync("http://203.0.113.9:5016");

        Assert.Null(choice.Address);
        Assert.True(choice.NotRegistered);
    }

    [Fact]
    public async Task ABrowserAddressTheServerLearnsAboutLater_IsRegisteredBeforeItIsChosen()
    {
        await _world.LinkAsync();
        Assert.True((await _world.ReturnAddresses.ChooseAsync("http://192.168.1.50:5016")).NotRegistered);
        _world.AddressSource.Origins.Add("http://192.168.1.50:5016");

        var choice = await _world.ReturnAddresses.ChooseAsync("http://192.168.1.50:5016");

        Assert.Equal("http://192.168.1.50:5016" + Callback, choice.Address);
        Assert.Contains("http://192.168.1.50:5016" + Callback, _world.Fake.RedirectUrisOf(_world.Fake.LastRegisteredClientId!));
    }

    [Fact]
    public async Task WhileUnlinked_NothingIsEverSent_ToChooseOrSyncAddresses()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy);

        var sync = await world.ReturnAddresses.SyncAsync();
        var choice = await world.ReturnAddresses.ChooseAsync(TuvimaIdWorld.HomeOrigin);

        Assert.Equal(0, spy.Count);
        Assert.Equal(TuvimaIdReturnAddressOutcome.NotLinked, sync.Outcome);
        Assert.Equal(TuvimaIdReturnAddressOutcome.NotLinked, choice.Failure);
    }

    [Fact]
    public async Task TuvimaIdRefusingTheAddresses_IsReportedAsRejected_NotAsUnreachable()
    {
        await _world.LinkAsync();
        _world.AddressSource.Origins.Add("http://192.168.1.77:5016");
        _world.Network.Intercept = request => request.Method.Method == "PATCH"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"bad_redirect\"}", System.Text.Encoding.UTF8, "application/json") }
            : null;

        var result = await _world.ReturnAddresses.SyncAsync();

        Assert.Equal(TuvimaIdReturnAddressOutcome.Rejected, result.Outcome);
    }
}
