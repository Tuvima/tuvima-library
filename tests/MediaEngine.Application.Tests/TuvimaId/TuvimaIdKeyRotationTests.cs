using System.Text.Json.Nodes;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Key rotation that survives a crash, a lost answer and a call made at the same time (contract 3.4): the new key is saved as pending before
/// Tuvima ID is asked, becomes current only on 204, and a token request that fails with the current key tries the pending one before anything is
/// taken for an unlink.
/// </summary>
public sealed class TuvimaIdKeyRotationTests : IDisposable
{
    private const string KeysPath = "/api/servers/me/keys";

    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static string Thumbprint(System.Security.Cryptography.ECDsa key) => TuvimaIdJose.Thumbprint(key);

    private async Task<string?> PendingThumbprintAsync()
    {
        using var pending = await _world.Keys.LoadPendingAsync();
        return pending is null ? null : Thumbprint(pending);
    }

    /// <summary>Makes the answer to the key rotation request get lost: Tuvima ID processes it (or not), and the Engine only sees a network failure.</summary>
    private void LoseTheAnswerToTheKeyRequest(bool tuvimaIdProcessesIt)
    {
        _world.Network.Intercept = request =>
        {
            if (request.RequestUri!.AbsolutePath != KeysPath)
            {
                return null;
            }

            if (tuvimaIdProcessesIt)
            {
                using var http = new HttpClient(_world.Fake, disposeHandler: false);
                using var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = request.Content };
                copy.Headers.Authorization = request.Headers.Authorization;
                http.SendAsync(copy).GetAwaiter().GetResult().Dispose();
            }

            throw new HttpRequestException("the answer was lost");
        };
    }

    [Fact]
    public async Task TheNewKey_IsSavedAsPending_BeforeTuvimaIdIsAsked_AndBecomesCurrentOnlyAfter204()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        string? pendingWhenAsked = null;
        string? currentWhenAsked = null;
        _world.Network.Intercept = request =>
        {
            if (request.RequestUri!.AbsolutePath == KeysPath)
            {
                pendingWhenAsked = PendingThumbprintAsync().GetAwaiter().GetResult();
                currentWhenAsked = _world.LocalKeyThumbprintAsync().GetAwaiter().GetResult();
            }

            return null;
        };

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Rotated, outcome);
        Assert.NotNull(pendingWhenAsked);
        Assert.NotEqual(oldThumbprint, pendingWhenAsked);
        Assert.Equal(oldThumbprint, currentWhenAsked);
        Assert.Equal(pendingWhenAsked, await _world.LocalKeyThumbprintAsync());
        Assert.Equal(pendingWhenAsked, (await _world.Repository.GetAsync())!.KeyThumbprint);
        Assert.Null(await PendingThumbprintAsync());
    }

    [Fact]
    public async Task ADefiniteRefusal_DiscardsThePendingKey_AndKeepsTheOldOne()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        _world.Fake.RefuseNextKeyRotation = true;

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Rejected, outcome);
        Assert.Null(await PendingThumbprintAsync());
        Assert.Equal(oldThumbprint, await _world.LocalKeyThumbprintAsync());
        Assert.True((await _world.ServerClient.GetAsync("me")).Succeeded);
    }

    [Fact]
    public async Task ACallMadeDuringARotation_WaitsForIt_AndIsSignedWithTheKeyTuvimaIdThenHolds()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        using var asked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _world.Network.Intercept = request =>
        {
            if (request.RequestUri!.AbsolutePath == KeysPath)
            {
                asked.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }

            return null;
        };

        var rotation = Task.Run(() => _world.Links.RotateKeyAsync());
        Assert.True(asked.Wait(TimeSpan.FromSeconds(10)));
        var during = Task.Run(() => _world.ServerClient.GetAsync("me"));
        await Task.Delay(300);
        Assert.False(during.IsCompleted);
        release.Set();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Rotated, await rotation);
        var result = await during;
        Assert.True(result.Succeeded);
        Assert.NotEqual(oldThumbprint, await _world.LocalKeyThumbprintAsync());
        Assert.True((await _world.Repository.GetAsync())!.IsLinked);
        Assert.Empty(_world.Fake.AssertionRejections);
    }

    [Fact]
    public async Task ACrashAfterTuvimaIdTookTheKey_BeforeItWasMadeCurrent_IsSettledByTheNextCall()
    {
        await _world.LinkAsync();
        await _world.ServerClient.GetAsync("me");
        using var next = TuvimaIdJose.NewKey();
        await _world.Keys.SavePendingAsync(next);
        var accepted = await _world.ServerClient.PostAsync("me/keys", new JsonObject { ["publicKey"] = TuvimaIdJose.PublicJwk(next) });
        Assert.Equal(204, accepted.StatusCode);
        var afterRestart = _world.RestartedClient();

        var result = await afterRestart.GetAsync("me");

        Assert.True(result.Succeeded);
        Assert.Equal(Thumbprint(next), await _world.LocalKeyThumbprintAsync());
        Assert.Equal(Thumbprint(next), (await _world.Repository.GetAsync())!.KeyThumbprint);
        Assert.Null(await PendingThumbprintAsync());
        Assert.Equal(TuvimaIdLinkStates.Linked, (await _world.Links.GetStatusAsync()).State);
    }

    [Fact]
    public async Task ACrashBetweenNotingTheNewKeyAndMovingIt_IsFinishedByTheNextRead_NotTakenForALostKey()
    {
        await _world.LinkAsync();
        await _world.ServerClient.GetAsync("me");
        using var next = TuvimaIdJose.NewKey();
        await _world.Keys.SavePendingAsync(next);
        await _world.ServerClient.PostAsync("me/keys", new JsonObject { ["publicKey"] = TuvimaIdJose.PublicJwk(next) });
        await _world.Repository.SaveKeyThumbprintAsync(Thumbprint(next));

        var status = await _world.Links.GetStatusAsync();

        Assert.Equal(TuvimaIdLinkStates.Linked, status.State);
        Assert.True(status.HasKey);
        Assert.Equal(Thumbprint(next), await _world.LocalKeyThumbprintAsync());
        Assert.Null(await PendingThumbprintAsync());
        Assert.True((await _world.RestartedClient().GetAsync("me")).Succeeded);
    }

    [Fact]
    public async Task ALost204_KeepsThePendingKey_AndTheNextCallFindsThatTuvimaIdHoldsIt()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        LoseTheAnswerToTheKeyRequest(tuvimaIdProcessesIt: true);

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Unreachable, outcome);
        var pending = await PendingThumbprintAsync();
        Assert.NotNull(pending);
        Assert.Equal(oldThumbprint, await _world.LocalKeyThumbprintAsync());
        Assert.Equal(pending, _world.Fake.PublicKeyThumbprintOf(_world.Fake.LastRegisteredClientId!));
        _world.Network.Intercept = null;

        var result = await _world.ServerClient.GetAsync("me");

        Assert.True(result.Succeeded);
        Assert.Equal(pending, await _world.LocalKeyThumbprintAsync());
        Assert.Equal(pending, (await _world.Repository.GetAsync())!.KeyThumbprint);
        Assert.Null(await PendingThumbprintAsync());
        Assert.True((await _world.Repository.GetAsync())!.IsLinked);
    }

    [Fact]
    public async Task ALost204ThatTuvimaIdNeverProcessed_IsSettledByTheNextCall_WithTheOldKey()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        LoseTheAnswerToTheKeyRequest(tuvimaIdProcessesIt: false);
        Assert.Equal(TuvimaIdKeyRotationOutcome.Unreachable, await _world.Links.RotateKeyAsync());
        Assert.NotNull(await PendingThumbprintAsync());
        _world.Network.Intercept = null;

        var result = await _world.ServerClient.GetAsync("me");

        Assert.True(result.Succeeded);
        Assert.Equal(oldThumbprint, await _world.LocalKeyThumbprintAsync());
        Assert.Null(await PendingThumbprintAsync());
        Assert.True((await _world.Repository.GetAsync())!.IsLinked);
    }

    [Fact]
    public async Task ARotationStartedWhileAnEarlierOneIsUnsettled_SettlesItFirst_SoNoKeyTuvimaIdHoldsIsLost()
    {
        await _world.LinkAsync();
        LoseTheAnswerToTheKeyRequest(tuvimaIdProcessesIt: true);
        await _world.Links.RotateKeyAsync();
        var firstNew = await PendingThumbprintAsync();
        _world.Network.Intercept = null;

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Rotated, outcome);
        var current = await _world.LocalKeyThumbprintAsync();
        Assert.NotEqual(firstNew, current);
        Assert.Equal(current, _world.Fake.PublicKeyThumbprintOf(_world.Fake.LastRegisteredClientId!));
        Assert.Null(await PendingThumbprintAsync());
        Assert.True((await _world.ServerClient.GetAsync("me")).Succeeded);
    }

    [Fact]
    public async Task WhenNeitherTheCurrentNorThePendingKeyIsAccepted_TheLinkIsMarkedUnlinked_AndBothKeysAreKept()
    {
        await _world.LinkAsync();
        LoseTheAnswerToTheKeyRequest(tuvimaIdProcessesIt: false);
        await _world.Links.RotateKeyAsync();
        _world.Network.Intercept = null;
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        var before = _world.Fake.TokenRequestCount;

        var result = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.UnlinkedByTuvimaId, result.Outcome);
        Assert.Equal(before + 4, _world.Fake.TokenRequestCount);
        Assert.NotNull(await PendingThumbprintAsync());
        Assert.Equal(TuvimaIdKeyState.Present, await _world.Keys.GetStateAsync());
        Assert.NotNull((await _world.Repository.GetAsync())!.DroppedByTuvimaIdAt);
    }

    [Fact]
    public async Task ARotationWhileNotLinked_SavesNoPendingKey()
    {
        Assert.Equal(TuvimaIdKeyRotationOutcome.NotLinked, await _world.Links.RotateKeyAsync());
        Assert.Null(await PendingThumbprintAsync());
        Assert.Empty(_world.Fake.Requests);
    }
}
