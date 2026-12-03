using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Linking this server to Tuvima ID (spec tuvima-id-sign-in, ID-WP1; contract 3.1, 3.2 and 3.4), run against the fake Tuvima ID that follows
/// the contract, with a real temporary data store and keys folder.
/// </summary>
public sealed class TuvimaIdLinkingTests : IDisposable
{
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    // ---- identity and key are made lazily -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ABrandNewServer_HasNoInstallationIdOrKey_UntilTheOwnerStartsLinking()
    {
        var status = await _world.Links.GetStatusAsync();

        Assert.Equal(TuvimaIdLinkStates.NotLinked, status.State);
        Assert.Null(await _world.Repository.GetAsync());
        Assert.Equal(TuvimaIdKeyState.Missing, await _world.Keys.GetStateAsync());
        Assert.Empty(_world.Fake.Requests);
    }

    [Fact]
    public async Task StartingToLink_MakesTheInstallationIdAndKeyOnce_AndReusesThemTheSecondTime()
    {
        var first = await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        var record = await _world.Repository.GetAsync();
        var thumbprint = await _world.LocalKeyThumbprintAsync();

        var second = await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        Assert.Equal(TuvimaIdStartOutcomes.Started, first.Outcome);
        Assert.Equal(TuvimaIdStartOutcomes.Started, second.Outcome);
        Assert.Equal(FakeTuvimaId.UserCodeValue, first.UserCode);
        Assert.Equal("https://id.test/link?user_code=" + FakeTuvimaId.UserCodeValue, first.VerificationUriComplete);
        Assert.NotNull(record);
        Assert.Equal(32, record.InstallationId.Length);
        Assert.False(record.IsLinked);
        Assert.Equal(record.InstallationId, (await _world.Repository.GetAsync())!.InstallationId);
        Assert.Equal(thumbprint, await _world.LocalKeyThumbprintAsync());
    }

    [Fact]
    public async Task TheServerKey_IsLockedInTheKeysStore_AndNeverInTheDataStore()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        var file = Path.Combine(_world.ConfigDirectory, "secrets", TuvimaIdServerKeys.OwnerName + ".json");
        var onDisk = await File.ReadAllTextAsync(file);
        using var key = await _world.Keys.LoadAsync();
        var pkcs8 = Convert.ToBase64String(key!.ExportPkcs8PrivateKey());

        Assert.Contains("tuvima.secrets", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain(pkcs8, onDisk, StringComparison.Ordinal);
        var record = await _world.Repository.GetAsync();
        Assert.DoesNotContain(pkcs8, JsonSerializer.Serialize(record), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AKeyFileThisComputerCannotOpen_ReadsAsCannotBeRead_AndANewLinkReplacesIt()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        var other = new TuvimaIdServerKeys(new MediaEngine.Storage.Secrets.ConfigFolderSecretsStore(
            _world.ConfigDirectory, new MediaEngine.Storage.Secrets.FixedSecretsRootKey(RandomNumberGenerator.GetBytes(32))));

        Assert.Equal(TuvimaIdKeyState.CannotBeRead, await other.GetStateAsync());
        Assert.Null(await other.LoadAsync());
        using var replacement = await other.GetOrCreateAsync();
        Assert.Equal(TuvimaIdKeyState.Present, await other.GetStateAsync());
    }

    // ---- linking happy path and the device flow -----------------------------------------------------------------------------------------

    [Fact]
    public async Task LinkingHappyPath_StoresTheServerAndSendsTheContractRegistration()
    {
        var finished = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.Linked, finished.Outcome);
        var record = (await _world.Repository.GetAsync())!;
        Assert.True(record.IsLinked);
        Assert.Equal(_world.Fake.LastRegisteredClientId, record.ClientId);
        Assert.Equal(TuvimaIdWorld.ServerName, record.ServerName);
        Assert.Equal(_world.Fake.LastRegisteredHostname, record.Hostname);
        Assert.Equal("plan-proof-1", record.PlanProof);
        Assert.Equal(await _world.LocalKeyThumbprintAsync(), record.KeyThumbprint);
        Assert.Equal(record.KeyThumbprint, _world.Fake.PublicKeyThumbprintOf(record.ClientId!));

        var status = await _world.Links.GetStatusAsync();
        Assert.Equal(TuvimaIdLinkStates.Linked, status.State);
        Assert.True(status.HasKey);
        Assert.Equal(TuvimaIdWorld.ServerName, status.ServerName);
    }

    [Fact]
    public async Task TheHiddenTuvimaAddress_IsStored_ButNeverInAnyAnswerTheEngineGives()
    {
        await _world.LinkAsync();
        var hostname = _world.Fake.LastRegisteredHostname!;

        var answers = new object[]
        {
            await _world.Links.GetStatusAsync(),
            await _world.Links.PollLinkAsync(),
            await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName),
        };

        foreach (var answer in answers)
        {
            Assert.DoesNotContain(hostname, JsonSerializer.Serialize(answer), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task WhileTheOwnerHasNotApproved_ChecksSayPending_AndNeverAskTuvimaIdFasterThanItsInterval()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        var tooSoon = await _world.Links.PollLinkAsync();
        Assert.Equal(TuvimaIdPollOutcomes.Pending, tooSoon.Outcome);
        Assert.Equal(0, _world.Fake.DeviceCodePollCount);

        _world.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(TuvimaIdPollOutcomes.Pending, (await _world.Links.PollLinkAsync()).Outcome);
        Assert.Equal(1, _world.Fake.DeviceCodePollCount);
        Assert.Equal(TuvimaIdLinkStates.Linking, (await _world.Links.GetStatusAsync()).State);
    }

    [Fact]
    public async Task SlowDown_MakesTheNextCheckWaitFiveSecondsLonger()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        _world.Fake.SlowDownNext = true;
        _world.Clock.Advance(TimeSpan.FromSeconds(5));
        await _world.Links.PollLinkAsync();

        _world.Clock.Advance(TimeSpan.FromSeconds(6));
        await _world.Links.PollLinkAsync();
        Assert.Equal(1, _world.Fake.DeviceCodePollCount);

        _world.Clock.Advance(TimeSpan.FromSeconds(5));
        await _world.Links.PollLinkAsync();
        Assert.Equal(2, _world.Fake.DeviceCodePollCount);
    }

    [Fact]
    public async Task ADeniedCode_EndsLinking_AndLeavesNothingLinked()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        _world.Fake.DenyDevice = true;
        _world.Clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Equal(TuvimaIdPollOutcomes.Denied, (await _world.Links.PollLinkAsync()).Outcome);
        Assert.Equal(TuvimaIdPollOutcomes.NotStarted, (await _world.Links.PollLinkAsync()).Outcome);
        Assert.Equal(TuvimaIdLinkStates.NotLinked, (await _world.Links.GetStatusAsync()).State);
    }

    [Fact]
    public async Task ACodeThatRanOut_IsReported_WhetherTuvimaIdOrTheClockSaysSo()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        _world.Fake.ExpireDevice = true;
        _world.Clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(TuvimaIdPollOutcomes.Expired, (await _world.Links.PollLinkAsync()).Outcome);

        _world.Fake.ExpireDevice = false;
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        _world.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(TuvimaIdPollOutcomes.Expired, (await _world.Links.PollLinkAsync()).Outcome);
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_StartingSaysSo_AndNothingIsPending()
    {
        _world.Fake.DeviceEndpointDown = true;

        var started = await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        Assert.Equal(TuvimaIdStartOutcomes.Unreachable, started.Outcome);
        Assert.Equal(TuvimaIdPollOutcomes.NotStarted, (await _world.Links.PollLinkAsync()).Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankServerName_IsRefusedBeforeAnythingIsSent(string name)
    {
        var started = await _world.Links.StartLinkAsync(name);

        Assert.Equal(TuvimaIdStartOutcomes.BadName, started.Outcome);
        Assert.Empty(_world.Fake.Requests);
        Assert.Null(await _world.Repository.GetAsync());
    }

    [Fact]
    public async Task ALinkedServer_CannotStartLinkingAgain()
    {
        await _world.LinkAsync();

        var again = await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        Assert.Equal(TuvimaIdStartOutcomes.AlreadyLinked, again.Outcome);
    }

    // ---- every registration error maps to a typed result --------------------------------------------------------------------------------

    [Fact]
    public async Task NoPlan_IsReportedWithTheSubscribeAddress_AndLinksNothing()
    {
        _world.Fake.PlanRequired = true;

        var finished = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.PlanRequired, finished.Outcome);
        Assert.Equal(FakeTuvimaId.SubscribeUrl, finished.SubscribeUrl);
        Assert.False((await _world.Repository.GetAsync())!.IsLinked);
    }

    [Fact]
    public async Task ASubscribeAddressThatIsNotWebAddress_IsNeverPassedOn()
    {
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/api/servers"
            ? new HttpResponseMessage(HttpStatusCode.PaymentRequired) { Content = new StringContent("""{"error":"plan_required","subscribeUrl":"javascript:alert(1)"}""") }
            : null;

        var finished = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.PlanRequired, finished.Outcome);
        Assert.Null(finished.SubscribeUrl);
    }

    [Fact]
    public async Task ASubscribeAddressOnAnotherSite_IsNeverPassedOn()
    {
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/api/servers"
            ? new HttpResponseMessage(HttpStatusCode.PaymentRequired) { Content = new StringContent("""{"error":"plan_required","subscribeUrl":"https://evil.test/subscribe"}""") }
            : null;

        var finished = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.PlanRequired, finished.Outcome);
        Assert.Null(finished.SubscribeUrl);
    }

    [Theory]
    [InlineData("https://evil.test/link")]
    [InlineData("http://id.test/link")]
    [InlineData("https://user:secret@id.test/link")]
    [InlineData("javascript:alert(1)")]
    public async Task ACodeAddressThatIsNotHttpsOnTuvimaIdsOwnSite_IsNotUsed(string address)
    {
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/connect/device"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"device_code":"d","user_code":"AAAA-BBBB","verification_uri":"{{address}}","expires_in":600,"interval":5}"""),
            }
            : null;

        var started = await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        Assert.Equal(TuvimaIdStartOutcomes.Unreachable, started.Outcome);
        Assert.Null(started.VerificationUri);
        Assert.Equal(TuvimaIdPollOutcomes.NotStarted, (await _world.Links.PollLinkAsync()).Outcome);
    }

    [Fact]
    public async Task TheServerLimit_IsReportedWithTheLimit()
    {
        _world.Fake.ServerLimit = 0;

        var finished = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.ServerLimit, finished.Outcome);
        Assert.Equal(0, finished.ServerLimit);
    }

    [Fact]
    public async Task AnAppThatIsNotLive_IsReported()
    {
        _world.Fake.AppUnavailable = true;

        Assert.Equal(TuvimaIdPollOutcomes.AppUnavailable, (await _world.LinkAsync()).Outcome);
    }

    [Theory]
    [InlineData("bad_key")]
    [InlineData("bad_name")]
    [InlineData("bad_redirect")]
    [InlineData("bad_request")]
    public async Task ARefusedKeyNameOrReturnAddress_IsReportedAsRejected(string code)
    {
        _world.Fake.RefuseNextRegistrationWith = code;

        var finished = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.Rejected, finished.Outcome);
        Assert.False((await _world.Repository.GetAsync())!.IsLinked);
    }

    [Fact]
    public async Task AnApprovalThatRanOut_IsReportedAsUnauthorized()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        _world.Fake.ApproveDevice();
        _world.Clock.Advance(TimeSpan.FromSeconds(6));
        _world.Fake.RegistrationFailuresBeforeSuccess = 1;
        Assert.Equal(TuvimaIdPollOutcomes.Unreachable, (await _world.Links.PollLinkAsync()).Outcome);

        _world.Fake.ExpireLinkTokens();
        _world.Clock.Advance(TimeSpan.FromSeconds(6));

        var finished = await _world.Links.PollLinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.Unauthorized, finished.Outcome);
        Assert.Contains("Your servers", finished.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApprovalRefusedOnTheFirstTry_DoesNotSendTheOwnerLookingForALeftoverEntry()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        _world.Fake.ApproveDevice();
        _world.Clock.Advance(TimeSpan.FromSeconds(6));
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/api/servers"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"error":"unauthorized"}""") }
            : null;

        var finished = await _world.Links.PollLinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.Unauthorized, finished.Outcome);
        Assert.DoesNotContain("Your servers", finished.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedRegistration_KeepsTheApproval_AndTheNextCheckFinishesLinking()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        _world.Fake.ApproveDevice();
        _world.Fake.RegistrationFailuresBeforeSuccess = 1;
        _world.Clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(TuvimaIdPollOutcomes.Unreachable, (await _world.Links.PollLinkAsync()).Outcome);

        _world.Clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Equal(TuvimaIdPollOutcomes.Linked, (await _world.Links.PollLinkAsync()).Outcome);
        Assert.Equal(1, _world.Fake.DeviceCodePollCount);
    }

    // ---- unlinking -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Unlinking_TellsTuvimaId_ThenRemovesTheLinkAndKeyHere()
    {
        await _world.LinkAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;

        var result = await _world.Links.UnlinkAsync();

        Assert.Equal(TuvimaIdUnlinkOutcomes.Unlinked, result.Outcome);
        Assert.False(_world.Fake.HasServers);
        Assert.Null(await _world.Repository.GetAsync());
        Assert.Equal(TuvimaIdKeyState.Missing, await _world.Keys.GetStateAsync());
        Assert.Equal(TuvimaIdLinkStates.NotLinked, (await _world.Links.GetStatusAsync()).State);
        Assert.Contains(_world.Fake.Requests, request => request.Method == "DELETE" && request.Path == "/api/servers/me");
        Assert.NotNull(clientId);
    }

    [Fact]
    public async Task Unlinking_WhenTuvimaIdCannotBeReached_ChangesNothing()
    {
        await _world.LinkAsync();
        _world.Network.Intercept = request => request.Method == HttpMethod.Delete ? throw new HttpRequestException("network down") : null;

        var result = await _world.Links.UnlinkAsync();

        Assert.Equal(TuvimaIdUnlinkOutcomes.Unreachable, result.Outcome);
        Assert.True((await _world.Repository.GetAsync())!.IsLinked);
        Assert.Equal(TuvimaIdKeyState.Present, await _world.Keys.GetStateAsync());
    }

    [Fact]
    public async Task Unlinking_AServerThatIsNotLinked_IsHarmless()
    {
        var result = await _world.Links.UnlinkAsync();

        Assert.Equal(TuvimaIdUnlinkOutcomes.NotLinked, result.Outcome);
        Assert.Empty(_world.Fake.Requests);
    }

    [Fact]
    public async Task Unlinking_AfterLinkingWasStartedButNeverFinished_RemovesTheUnusedKey()
    {
        await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        await _world.Links.UnlinkAsync();

        Assert.Null(await _world.Repository.GetAsync());
        Assert.Equal(TuvimaIdKeyState.Missing, await _world.Keys.GetStateAsync());
    }

    [Fact]
    public async Task WhenTuvimaIdSaysInvalidClient_TheLinkIsMarkedUnlinked_AndTheKeyIsKept()
    {
        await _world.LinkAsync();
        var thumbprint = await _world.LocalKeyThumbprintAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);

        var result = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.UnlinkedByTuvimaId, result.Outcome);
        var record = (await _world.Repository.GetAsync())!;
        Assert.False(record.IsLinked);
        Assert.NotNull(record.DroppedByTuvimaIdAt);
        Assert.Equal(TuvimaIdKeyState.Present, await _world.Keys.GetStateAsync());
        Assert.Equal(thumbprint, await _world.LocalKeyThumbprintAsync());
        var status = await _world.Links.GetStatusAsync();
        Assert.Equal(TuvimaIdLinkStates.NotLinked, status.State);
        Assert.Equal("Unlinked from Tuvima ID.", status.Message);
    }

    [Fact]
    public async Task AfterTuvimaIdLetGo_NothingIsSentUntilTheOwnerLinksAgain()
    {
        await _world.LinkAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        await _world.ServerClient.GetAsync("me");
        var before = _world.Fake.Requests.Count;

        var again = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.NotLinked, again.Outcome);
        Assert.Equal(before, _world.Fake.Requests.Count);
        Assert.Equal("Unlinked from Tuvima ID.", (await _world.Links.GetStatusAsync()).Message);
    }

    [Fact]
    public async Task TheOwnerUnlinkingAfterTuvimaIdLetGo_RemovesTheKeptKeyAndRecord_WithoutCallingTuvimaId()
    {
        await _world.LinkAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        await _world.ServerClient.GetAsync("me");
        var before = _world.Fake.Requests.Count;

        var result = await _world.Links.UnlinkAsync();

        Assert.Equal(TuvimaIdUnlinkOutcomes.Unlinked, result.Outcome);
        Assert.Null(await _world.Repository.GetAsync());
        Assert.Equal(TuvimaIdKeyState.Missing, await _world.Keys.GetStateAsync());
        Assert.Equal(before, _world.Fake.Requests.Count);
        Assert.Null((await _world.Links.GetStatusAsync()).Message);
    }

    [Fact]
    public async Task LinkingAgainAfterTuvimaIdLetGo_MakesAFreshKeyAndInstallationId()
    {
        await _world.LinkAsync();
        var oldRecord = (await _world.Repository.GetAsync())!;
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        await _world.ServerClient.GetAsync("me");

        var finished = await _world.LinkAsync();

        Assert.Equal(TuvimaIdPollOutcomes.Linked, finished.Outcome);
        var record = (await _world.Repository.GetAsync())!;
        Assert.True(record.IsLinked);
        Assert.Null(record.DroppedByTuvimaIdAt);
        Assert.NotEqual(oldRecord.InstallationId, record.InstallationId);
        Assert.NotEqual(oldThumbprint, await _world.LocalKeyThumbprintAsync());
        Assert.True((await _world.ServerClient.GetAsync("me")).Succeeded);
    }

    [Fact]
    public async Task WhenTheClocksDifferByMoreThanAMinute_ARefusalIsPutDownToTheClock_AndTheLinkStays()
    {
        await _world.LinkAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        _world.Fake.DateHeaderOffset = TimeSpan.FromMinutes(10);

        var result = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.ClockOff, result.Outcome);
        var record = (await _world.Repository.GetAsync())!;
        Assert.True(record.IsLinked);
        Assert.Null(record.DroppedByTuvimaIdAt);
        Assert.Equal(TuvimaIdKeyState.Present, await _world.Keys.GetStateAsync());
        var status = await _world.Links.GetStatusAsync();
        Assert.Equal(TuvimaIdLinkStates.Linked, status.State);
        Assert.Contains("clock is off", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClocksThatAgreeToWithinAMinute_DoNotStopARefusalFromBeingBelievedAsAnUnlink()
    {
        await _world.LinkAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        _world.Fake.DateHeaderOffset = TimeSpan.FromSeconds(-45);

        var result = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.UnlinkedByTuvimaId, result.Outcome);
    }

    [Fact]
    public async Task ARefusalWithNoDateHeader_CannotBeBlamedOnTheClock()
    {
        await _world.LinkAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"error":"invalid_client"}""") }
            : null;

        var result = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.UnlinkedByTuvimaId, result.Outcome);
    }

    [Fact]
    public async Task TheClockNotice_GoesAwayOnceTuvimaIdAcceptsTheServerAgain()
    {
        await _world.LinkAsync();
        _world.Store.NoteClockOff(TimeSpan.FromMinutes(5));
        Assert.Contains("clock is off", (await _world.Links.GetStatusAsync()).Message, StringComparison.Ordinal);

        Assert.True((await _world.ServerClient.GetAsync("me")).Succeeded);

        Assert.Null((await _world.Links.GetStatusAsync()).Message);
    }

    [Fact]
    public async Task InvalidClient_IsBelievedOnlyAfterASecondFreshlySignedAssertionFailsToo()
    {
        await _world.LinkAsync();
        _world.Fake.UnlinkOnTuvimaSide(_world.Fake.LastRegisteredClientId!);
        var before = _world.Fake.TokenRequestCount;

        await _world.ServerClient.GetAsync("me");

        Assert.Equal(before + 2, _world.Fake.TokenRequestCount);
    }

    [Fact]
    public async Task ALaterPacket_CanTreatTheServerAsUnlinked_Directly_KeepingTheKey()
    {
        await _world.LinkAsync();

        await _world.Links.TreatAsUnlinkedAsync();

        Assert.False((await _world.Repository.GetAsync())!.IsLinked);
        Assert.Equal(TuvimaIdKeyState.Present, await _world.Keys.GetStateAsync());
        Assert.Equal("Unlinked from Tuvima ID.", (await _world.Links.GetStatusAsync()).Message);
    }

    // ---- a restore without the key -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ALinkRecordWithoutItsKey_SaysTheServerNeedsToBeLinkedAgain_AndSendsNothing()
    {
        await _world.LinkAsync();
        await _world.Keys.DeleteAsync();
        var before = _world.Fake.Requests.Count;

        var status = await _world.Links.GetStatusAsync();
        var call = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdLinkStates.NeedsLinkAgain, status.State);
        Assert.False(status.HasKey);
        Assert.Equal("This server needs to be linked again.", status.Message);
        Assert.Equal(TuvimaIdCallOutcome.NeedsLinkAgain, call.Outcome);
        Assert.Equal(before, _world.Fake.Requests.Count);
    }

    [Fact]
    public async Task AKeyThatIsNotTheOneTheRecordNames_AlsoNeedsALinkAgain()
    {
        await _world.LinkAsync();
        using var stranger = TuvimaIdJose.NewKey();
        await _world.Keys.SaveAsync(stranger);

        Assert.Equal(TuvimaIdLinkStates.NeedsLinkAgain, (await _world.Links.GetStatusAsync()).State);
    }

    [Fact]
    public async Task UnlinkingAServerThatNeedsALinkAgain_RemovesOnlyTheLocalLink()
    {
        await _world.LinkAsync();
        await _world.Keys.DeleteAsync();
        var before = _world.Fake.Requests.Count;

        var result = await _world.Links.UnlinkAsync();

        Assert.Equal(TuvimaIdUnlinkOutcomes.Unlinked, result.Outcome);
        Assert.Equal(before, _world.Fake.Requests.Count);
        Assert.Null(await _world.Repository.GetAsync());
    }

    [Fact]
    public async Task StartingToLinkAgain_AfterARestoreWithoutTheKey_DropsTheStaleLinkAndMakesANewKey()
    {
        await _world.LinkAsync();
        var staleThumbprint = (await _world.Repository.GetAsync())!.KeyThumbprint;
        await _world.Keys.DeleteAsync();

        var started = await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        Assert.Equal(TuvimaIdStartOutcomes.Started, started.Outcome);
        Assert.False((await _world.Repository.GetAsync())!.IsLinked);
        Assert.NotEqual(staleThumbprint, await _world.LocalKeyThumbprintAsync());
    }

    // ---- key rotation --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RotatingTheKey_SwapsOnlyAfterTuvimaIdAnswers204_AndTheNewKeyWorksAtOnce()
    {
        await _world.LinkAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Rotated, outcome);
        var newThumbprint = await _world.LocalKeyThumbprintAsync();
        Assert.NotEqual(oldThumbprint, newThumbprint);
        Assert.Equal(newThumbprint, _world.Fake.PublicKeyThumbprintOf(clientId));
        Assert.Equal(newThumbprint, (await _world.Repository.GetAsync())!.KeyThumbprint);
        Assert.True((await _world.ServerClient.GetAsync("me")).Succeeded);
        Assert.Equal(TuvimaIdLinkStates.Linked, (await _world.Links.GetStatusAsync()).State);
    }

    [Fact]
    public async Task ARotationTuvimaIdRefuses_LeavesTheOldKeyInPlace()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        _world.Fake.RefuseNextKeyRotation = true;

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Rejected, outcome);
        Assert.Equal(oldThumbprint, await _world.LocalKeyThumbprintAsync());
        Assert.Equal(oldThumbprint, _world.Fake.PublicKeyThumbprintOf(_world.Fake.LastRegisteredClientId!));
        Assert.True((await _world.ServerClient.GetAsync("me")).Succeeded);
    }

    [Fact]
    public async Task AnAnswerThatIsNot204_DoesNotSwapTheKey()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/api/servers/me/keys" ? new HttpResponseMessage(HttpStatusCode.OK) : null;

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Rejected, outcome);
        Assert.Equal(oldThumbprint, await _world.LocalKeyThumbprintAsync());
    }

    [Fact]
    public async Task ARotationThatCannotReachTuvimaId_LeavesTheOldKeyInPlace()
    {
        await _world.LinkAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/api/servers/me/keys" ? throw new HttpRequestException("network down") : null;

        var outcome = await _world.Links.RotateKeyAsync();

        Assert.Equal(TuvimaIdKeyRotationOutcome.Unreachable, outcome);
        Assert.Equal(oldThumbprint, await _world.LocalKeyThumbprintAsync());
    }

    [Fact]
    public async Task TheRotationRequest_IsAuthenticatedWithTheOldKey()
    {
        await _world.LinkAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        string? thumbprintAtRotation = null;
        _world.Network.Intercept = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/servers/me/keys")
            {
                thumbprintAtRotation = _world.Fake.PublicKeyThumbprintOf(clientId);
            }

            return null;
        };

        await _world.Links.RotateKeyAsync();

        Assert.Equal(oldThumbprint, thumbprintAtRotation);
        Assert.Empty(_world.Fake.AssertionRejections);
    }
}
