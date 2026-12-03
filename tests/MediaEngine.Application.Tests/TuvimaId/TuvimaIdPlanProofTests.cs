using System.Net;
using System.Security.Cryptography;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>Spec tuvima-id-sign-in ID-WP5 and contract 6: the plan proof is fetched, checked in full, and kept until it runs out.</summary>
public sealed class TuvimaIdPlanProofTests : IDisposable
{
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static int Count(FakeTuvimaId fake, string path) => fake.Requests.Count(request => request.Path == path);

    private async Task<string?> StoredProofAsync() => (await _world.Repository.GetAsync())!.PlanProof;

    private async Task AdvanceAndRunAsync(TimeSpan by)
    {
        _world.Clock.Advance(by);
        await _world.Sync.RunDueWorkAsync();
    }

    [Fact]
    public async Task RightAfterLinking_BeforeTheFirstCheck_ThePlanReadsAsUnknownNotCheckedYet()
    {
        _world.Fake.SignedPlanProofs = true;
        await _world.LinkAsync();

        var facts = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.Unknown, facts.State);
        Assert.Equal(TuvimaIdPlanUnknownReason.NotCheckedYet, facts.UnknownReason);
        Assert.False(facts.IsFeatureAvailable(TuvimaIdPlanFeatures.SignIn));
    }

    [Fact]
    public async Task TheFirstPlanProof_IsFetchedRightAfterLinking_CheckedAndStored()
    {
        await _world.LinkWithSignedProofsAsync();

        var facts = await _world.Plan.GetAsync();
        var record = await _world.Repository.GetAsync();

        Assert.Equal(1, Count(_world.Fake, "/api/servers/me/plan-proof"));
        Assert.Equal(TuvimaIdPlanState.Active, facts.State);
        Assert.True(facts.IdSignInAvailable);
        Assert.True(facts.IsFeatureAvailable(TuvimaIdPlanFeatures.Connect));
        Assert.Equal(3, facts.Limits["servers"]);
        Assert.Equal(3, record!.PlanProof!.Split('.').Length);
        Assert.Equal(_world.Clock.GetUtcNow(), record.PlanProofFetchedAt);
    }

    [Fact]
    public async Task TheWatchFeatures_AreOnlyRecordedByName()
    {
        await _world.LinkWithSignedProofsAsync();

        var facts = await _world.Plan.GetAsync();
        var wire = await _world.Plan.GetStatusPlanAsync();

        Assert.True(facts.IsFeatureAvailable(TuvimaIdPlanFeatures.WatchChat));
        Assert.True(facts.IsFeatureAvailable(TuvimaIdPlanFeatures.WatchPlus));
        Assert.Equal(["sign_in", "connect", "watch_chat", "watch_plus"], wire.Features);
        Assert.False(facts.IsFeatureAvailable("something_else"));
    }

    [Theory]
    [InlineData("bad-signature")]
    [InlineData("wrong-audience")]
    [InlineData("wrong-server")]
    [InlineData("wrong-type")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-version")]
    [InlineData("expired")]
    [InlineData("issued-in-the-future")]
    public async Task AProofThatFailsACheck_IsRefused_ThePlanReadsAsUnknown_AndTheGoodProofIsNotReplaced(string fault)
    {
        await _world.LinkWithSignedProofsAsync();
        var good = await StoredProofAsync();
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var fake = _world.Fake;
        var now = _world.Clock.GetUtcNow() + TimeSpan.FromHours(25);
        switch (fault)
        {
            case "bad-signature": fake.PlanProofSignerOverride = stranger; break;
            case "wrong-audience": fake.PlanProofAudienceOverride = "srv_somebody_else"; break;
            case "wrong-server": fake.PlanProofSubjectOverride = Guid.NewGuid().ToString("D"); break;
            case "wrong-type": fake.PlanProofHeaderType = "JWT"; break;
            case "wrong-issuer": fake.PlanProofIssuerOverride = "https://evil.test/"; break;
            case "wrong-version": fake.PlanProofVersion = 2; break;
            case "expired":
                fake.PlanProofIssuedAtOffset = TimeSpan.FromDays(-3);
                fake.PlanProofExpiresAt = now - TimeSpan.FromHours(1);
                break;
            case "issued-in-the-future": fake.PlanProofIssuedAtOffset = TimeSpan.FromHours(2); break;
            default: throw new InvalidOperationException(fault);
        }

        await AdvanceAndRunAsync(TimeSpan.FromHours(25));

        var facts = await _world.Plan.GetAsync();
        Assert.Equal(TuvimaIdPlanState.Unknown, facts.State);
        Assert.Equal(TuvimaIdPlanUnknownReason.Rejected, facts.UnknownReason);
        Assert.False(facts.IsFeatureAvailable(TuvimaIdPlanFeatures.SignIn));
        Assert.Equal(good, await StoredProofAsync());
        Assert.NotNull((await _world.SyncRepository.GetAsync()).PlanProofRejectedAt);
    }

    [Theory]
    [InlineData("bad-signature", TuvimaIdPlanProofFailure.BadSignature)]
    [InlineData("wrong-audience", TuvimaIdPlanProofFailure.WrongAudience)]
    [InlineData("wrong-server", TuvimaIdPlanProofFailure.WrongServer)]
    [InlineData("wrong-type", TuvimaIdPlanProofFailure.WrongType)]
    [InlineData("wrong-algorithm", TuvimaIdPlanProofFailure.WrongAlgorithm)]
    [InlineData("unknown-key", TuvimaIdPlanProofFailure.UnknownKey)]
    [InlineData("garbage", TuvimaIdPlanProofFailure.Malformed)]
    public async Task TheVerifier_NamesWhichCheckFailed(string fault, TuvimaIdPlanProofFailure expected)
    {
        await _world.LinkWithSignedProofsAsync();
        var record = (await _world.Repository.GetAsync())!;
        var fake = _world.Fake;
        var clientId = record.ClientId!;
        var keys = TuvimaIdPlanProofKeys.Parse((await _world.SyncRepository.GetAsync()).PlanProofKeys)!;
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string proof;
        switch (fault)
        {
            case "bad-signature": proof = fake.MintPlanProof(clientId, record.ServerId!, stranger); break;
            case "wrong-audience": fake.PlanProofAudienceOverride = "srv_x"; proof = fake.MintPlanProof(clientId, record.ServerId!); break;
            case "wrong-server": proof = fake.MintPlanProof(clientId, Guid.NewGuid().ToString("D")); break;
            case "wrong-type": fake.PlanProofHeaderType = "JWT"; proof = fake.MintPlanProof(clientId, record.ServerId!); break;
            case "wrong-algorithm": proof = Rewrite(fake.MintPlanProof(clientId, record.ServerId!), header: "{\"alg\":\"none\",\"typ\":\"tuvima-plan+jwt\",\"kid\":\"pp-1\"}"); break;
            case "unknown-key": fake.AddPlanProofKey("pp-9", published: false); fake.UsePlanProofKey("pp-9"); proof = fake.MintPlanProof(clientId, record.ServerId!); break;
            default: proof = "not.a.jwt"; break;
        }

        var check = TuvimaIdPlanProofVerifier.Check(proof, keys, FakeTuvimaId.Issuer, clientId, record.ServerId!);

        Assert.Equal(expected, check.Failure);
        Assert.Null(check.Proof);
    }

    [Fact]
    public async Task AnUnknownKeyId_RefetchesTheKeyListOnce_AndNeverMoreOftenThanOnceAMinute()
    {
        await _world.LinkWithSignedProofsAsync();
        var fetchesAfterLinking = Count(_world.Fake, "/.well-known/plan-proof-keys");
        var fake = _world.Fake;
        fake.AddPlanProofKey("pp-2", published: false);
        fake.UsePlanProofKey("pp-2");

        // A day later the daily fetch finds a proof signed with a key the held list lacks: the list is fetched again (a day passed), then once more would be too soon.
        await AdvanceAndRunAsync(TimeSpan.FromHours(25));
        var afterFirstFailure = Count(fake, "/.well-known/plan-proof-keys");
        var tooSoon = await _world.KeySource.FetchAsync();

        Assert.Equal(1, fetchesAfterLinking);
        Assert.Equal(2, afterFirstFailure);
        Assert.Equal(TuvimaIdPlanProofKeyFetchFailure.TooSoon, tooSoon.Failure);
        Assert.Equal(afterFirstFailure, Count(fake, "/.well-known/plan-proof-keys"));
        Assert.Equal(TuvimaIdPlanUnknownReason.Rejected, (await _world.Plan.GetAsync()).UnknownReason);

        // A minute later the list may be fetched again; once the new key is published the next attempt (after the wait) is accepted.
        fake.PublishPlanProofKey("pp-2");
        _world.Clock.Advance(TimeSpan.FromSeconds(61));
        var allowed = await _world.KeySource.FetchAsync();
        Assert.Equal(TuvimaIdPlanProofKeyFetchFailure.None, allowed.Failure);
        Assert.True(allowed.Keys!.Contains("pp-2"));
        await AdvanceAndRunAsync(TimeSpan.FromMinutes(6));
        Assert.Equal(TuvimaIdPlanState.Active, (await _world.Plan.GetAsync()).State);
    }

    [Fact]
    public async Task ARotatedKey_ThatTheTuvimaIdListNowPublishes_IsPickedUpWithoutBeingRefused()
    {
        await _world.LinkWithSignedProofsAsync();
        var fake = _world.Fake;
        fake.AddPlanProofKey("pp-2", published: true);
        fake.UsePlanProofKey("pp-2");
        fake.QueueChange("plan_changed");

        // The next look at the changes feed finds plan_changed and asks for a new proof, which names a key the held list lacks.
        await AdvanceAndRunAsync(TimeSpan.FromMinutes(16));

        var facts = await _world.Plan.GetAsync();

        Assert.Equal(TuvimaIdPlanState.Active, facts.State);
        Assert.Equal(2, Count(fake, "/.well-known/plan-proof-keys"));
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_TheLastGoodProofKeepsEveryFeatureOn_UntilItsExp()
    {
        await _world.LinkWithSignedProofsAsync();
        _world.Network.Intercept = _ => throw new HttpRequestException("Tuvima ID is down");

        await AdvanceAndRunAsync(TimeSpan.FromHours(25));
        await AdvanceAndRunAsync(TimeSpan.FromDays(3));
        var afterThreeDays = await _world.Plan.GetAsync();
        _world.Clock.Advance(TimeSpan.FromDays(3.9));
        var justBeforeExp = await _world.Plan.GetAsync();
        _world.Clock.Advance(TimeSpan.FromDays(1));
        var afterExp = await _world.Plan.GetAsync();

        Assert.True(afterThreeDays.IdSignInAvailable);
        Assert.True(justBeforeExp.IdSignInAvailable);
        Assert.Equal(TuvimaIdPlanState.Unknown, afterExp.State);
        Assert.Equal(TuvimaIdPlanUnknownReason.Expired, afterExp.UnknownReason);
        Assert.False(afterExp.IdSignInAvailable);
        Assert.True(_world.Sync.Health.Unreachable);
    }

    [Fact]
    public async Task AGoodProofAfterARefusedOne_BringsThePlanBack()
    {
        await _world.LinkWithSignedProofsAsync();
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _world.Fake.PlanProofSignerOverride = stranger;
        await AdvanceAndRunAsync(TimeSpan.FromHours(25));
        Assert.Equal(TuvimaIdPlanState.Unknown, (await _world.Plan.GetAsync()).State);

        _world.Fake.PlanProofSignerOverride = null;
        await AdvanceAndRunAsync(TimeSpan.FromMinutes(6));

        Assert.Equal(TuvimaIdPlanState.Active, (await _world.Plan.GetAsync()).State);
        Assert.Null((await _world.SyncRepository.GetAsync()).PlanProofRejectedAt);
    }

    [Fact]
    public async Task ASuspendedServer_AnswersThePlanProofWith403_AndTheCardGetsTheReason()
    {
        await _world.LinkWithSignedProofsAsync();
        _world.Fake.SuspendServer(await _world.ClientIdAsync(), "Please contact Tuvima about your account.");

        await AdvanceAndRunAsync(TimeSpan.FromHours(25));

        var facts = await _world.Plan.GetAsync();
        Assert.Equal(TuvimaIdPlanState.Suspended, facts.State);
        Assert.Equal("Please contact Tuvima about your account.", facts.SuspendedReason);
        Assert.True(facts.IdSignInPaused);
        Assert.False(facts.IdSignInAvailable);
        var wire = await _world.Plan.GetStatusPlanAsync();
        Assert.Equal(TuvimaIdPlanStates.Suspended, wire.State);
        Assert.Equal("Please contact Tuvima about your account.", wire.SuspendedReason);
        Assert.Empty(wire.Features);
    }

    [Fact]
    public async Task APlanProofWithNoDates_IsAnOpenEndedPlan_ThatStaysActive()
    {
        await _world.LinkWithSignedProofsAsync();

        var facts = await _world.Plan.GetAsync();

        Assert.Null(facts.PaidThrough);
        Assert.Null(facts.GraceUntil);
        Assert.Equal(TuvimaIdPlanState.Active, facts.State);
    }

    [Fact]
    public void AProofThatIsTooLong_IsRefusedWithoutThrowing()
    {
        var keys = TuvimaIdPlanProofKeys.Parse(NewKeyList(out _))!;

        var check = TuvimaIdPlanProofVerifier.Check(new string('a', TuvimaIdPlanProofVerifier.MaxProofLength + 1), keys, FakeTuvimaId.Issuer, "srv", "id");

        Assert.Equal(TuvimaIdPlanProofFailure.Malformed, check.Failure);
    }

    [Theory]
    [InlineData("status", "\"gold\"")]
    [InlineData("features", "\"sign_in\"")]
    [InlineData("limits", "[1]")]
    [InlineData("paidThrough", "\"next tuesday\"")]
    [InlineData("exp", "99999999999999999999")]
    [InlineData("iat", "\"yesterday\"")]
    public void AProofWithAnUnreadableClaim_IsRefusedAsBadClaims_EvenWhenItIsProperlySigned(string claim, string json)
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = TuvimaIdPlanProofKeys.Parse(NewKeyList(out var keyJson, signer))!;
        var now = DateTimeOffset.UtcNow;
        var payload = System.Text.Json.Nodes.JsonNode.Parse(
            $$$"""{"iss":"{{{FakeTuvimaId.Issuer.AbsoluteUri}}}","aud":"srv_a","sub":"id","v":1,"iat":{{{now.ToUnixTimeSeconds()}}},"exp":{{{now.AddDays(1).ToUnixTimeSeconds()}}},"status":"active","features":["sign_in"],"limits":{"servers":3}}""")!.AsObject();
        payload[claim] = System.Text.Json.Nodes.JsonNode.Parse(json);

        var check = TuvimaIdPlanProofVerifier.Check(Sign(payload, signer), keys, FakeTuvimaId.Issuer, "srv_a", "id");

        Assert.Equal(TuvimaIdPlanProofFailure.BadClaims, check.Failure);
        Assert.NotNull(keyJson);
    }

    [Fact]
    public void AProperlySignedProof_WithEveryClaimRight_IsAccepted()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = TuvimaIdPlanProofKeys.Parse(NewKeyList(out _, signer))!;
        var now = DateTimeOffset.UtcNow;
        var payload = System.Text.Json.Nodes.JsonNode.Parse(
            $$$"""{"iss":"{{{FakeTuvimaId.Issuer.AbsoluteUri}}}","aud":"srv_a","sub":"id","v":1,"iat":{{{now.ToUnixTimeSeconds()}}},"exp":{{{now.AddDays(1).ToUnixTimeSeconds()}}},"status":"grace","features":["sign_in","watch_plus"],"limits":{"servers":3},"paidThrough":"2026-12-20T00:00:00Z","graceUntil":"2026-12-27T00:00:00Z"}""")!.AsObject();

        var check = TuvimaIdPlanProofVerifier.Check(Sign(payload, signer), keys, FakeTuvimaId.Issuer, "srv_a", "id");

        Assert.True(check.IsValid);
        Assert.Equal(TuvimaIdPlanStatus.Grace, check.Proof!.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero), check.Proof.GraceUntil);
        Assert.Equal(["sign_in", "watch_plus"], check.Proof.Features);
    }

    private static string Sign(System.Text.Json.Nodes.JsonObject payload, ECDsa key)
    {
        var header = "{\"alg\":\"ES256\",\"typ\":\"tuvima-plan+jwt\",\"kid\":\"k\"}";
        var input = System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(header)) + "."
            + System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(payload.ToJsonString()));
        return input + "." + System.Buffers.Text.Base64Url.EncodeToString(key.SignData(System.Text.Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256));
    }

    private static string NewKeyList(out string json, ECDsa? signer = null)
    {
        using var own = signer is null ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        var key = signer ?? own!;
        var point = key.ExportParameters(false).Q;
        json = $$"""{"keys":[{"kty":"EC","crv":"P-256","kid":"k","x":"{{System.Buffers.Text.Base64Url.EncodeToString(point.X!)}}","y":"{{System.Buffers.Text.Base64Url.EncodeToString(point.Y!)}}"}]}""";
        return json;
    }

    /// <summary>Swaps the header of a signed proof for another (the signature then no longer matches, but the header is read first).</summary>
    private static string Rewrite(string proof, string header)
    {
        var parts = proof.Split('.');
        return System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(header)) + "." + parts[1] + "." + parts[2];
    }
}
