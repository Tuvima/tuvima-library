using Dapper;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Spec tuvima-id-sign-in, ID-WP4 and ID-WP6 against the fake Tuvima ID: an invitation sign-in (the emailed reference answered only for the invited address),
/// the optional email invitation, a profile's name sent to Tuvima ID, and the plain "is Tuvima ID sign-in available" answer for the sign-in page.
/// Under the no-email spec Library never sends or keeps an address of its own: the only address here is the one an administrator types for one invitation.
/// </summary>
public sealed class TuvimaIdInvitationsAndNamesTests : IDisposable
{
    private const string Code = "WD5N8RB3CJ";
    private const string InvitedAddress = "sam@example.com";

    private readonly TuvimaIdWorld _world = new();
    private readonly LogSpy<TuvimaIdEmailInvitations> _inviteLog = new();
    private readonly LogSpy<TuvimaIdNameSync> _nameLog = new();

    public void Dispose() => _world.Dispose();

    private FakeTuvimaId Fake => _world.Fake;

    private TuvimaIdEmailInvitations Invitations() => new(_world.ServerClient, _world.Clock, _inviteLog);

    private static TuvimaIdSignInStart InvitationStart(string? inviteRef = null, string? code = Code) =>
        new("invitation", TuvimaIdWorld.HomeOrigin, "/invite/" + Code, "Sam", null, null, code, inviteRef);

    private async Task<(TuvimaIdSignInCompletion Completed, IReadOnlyDictionary<string, string> Pushed)> SignInAsync(TuvimaIdSignInStart start, FakeTuvimaId.FakePerson person)
    {
        var begun = await _world.SignIn.BeginAsync(start);
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, begun.Outcome);
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), person);
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        var completed = await _world.SignIn.CompleteAsync(query["state"] ?? string.Empty, query["code"], query["error"], begun.BrowserBinding!);
        return (completed, Fake.PushedRequests[^1]);
    }

    private async Task<string> EmailedReferenceAsync()
    {
        await _world.LinkAsync();
        var sent = await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(7));
        Assert.Equal(TuvimaIdInvitationOutcomes.Sent, sent.Outcome);
        return Assert.Single(Fake.Invitations).Ref;
    }

    // ---- an invitation sign-in -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnInvitationSignIn_ByLinkOrQr_NeedsNoReference_AndCarriesTheCodeThrough()
    {
        await _world.LinkAsync();

        var (completed, pushed) = await SignInAsync(InvitationStart(), new FakeTuvimaId.FakePerson("p1"));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
        Assert.Equal("invitation", completed.Verified!.Purpose);
        Assert.Equal(Code, completed.Verified.InvitationCode);
        Assert.DoesNotContain("tuvima_invite", pushed.Keys);
    }

    [Fact]
    public async Task AnEmailedInvitation_SendsItsReferenceInsideThePushedRequest_AndVerifiesForTheInvitedAddress()
    {
        var reference = await EmailedReferenceAsync();

        var (completed, pushed) = await SignInAsync(InvitationStart(reference), new FakeTuvimaId.FakePerson("p1", InvitedAddress));

        Assert.Equal(reference, pushed["tuvima_invite"]);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
        Assert.Equal(Code, completed.Verified!.InvitationCode);
    }

    [Theory]
    [InlineData("someone.else@example.com")]
    [InlineData(null)]
    public async Task AnEmailedInvitation_SignedInByAnotherPerson_VerifiesNothing(string? verifiedEmail)
    {
        var reference = await EmailedReferenceAsync();

        var (completed, _) = await SignInAsync(InvitationStart(reference), new FakeTuvimaId.FakePerson("p2", verifiedEmail));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.InvitationEmailMismatch, completed.Outcome);
        Assert.Null(completed.Verified);
        Assert.Contains("different email address", completed.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("inv/../x")]
    [InlineData("")]
    public async Task AReferenceThatIsNotPlainText_IsRefusedBeforeAnythingIsSent(string reference)
    {
        await _world.LinkAsync();

        var begun = await _world.SignIn.BeginAsync(InvitationStart(reference));

        Assert.Equal(TuvimaIdSignInBeginOutcomes.BadRequest, begun.Outcome);
        Assert.Empty(Fake.PushedRequests);
    }

    [Fact]
    public async Task AReferenceOnAnythingButAnInvitation_IsRefused()
    {
        await _world.LinkAsync();

        var begun = await _world.SignIn.BeginAsync(new TuvimaIdSignInStart("sign_in", TuvimaIdWorld.HomeOrigin, "/read", "Sam", null, null, null, "inv_abc"));

        Assert.Equal(TuvimaIdSignInBeginOutcomes.BadRequest, begun.Outcome);
    }

    [Fact]
    public async Task AnInvitationSignIn_WithoutACode_IsRefused()
    {
        await _world.LinkAsync();

        var begun = await _world.SignIn.BeginAsync(InvitationStart(code: null));

        Assert.Equal(TuvimaIdSignInBeginOutcomes.BadRequest, begun.Outcome);
    }

    // ---- the optional email invitation ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnEmailInvitation_IsPostedToTuvimaId_AndShownMasked()
    {
        await _world.LinkAsync();
        var ends = _world.Clock.GetUtcNow().AddDays(7);

        var result = await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, ends);

        Assert.Equal(TuvimaIdInvitationOutcomes.Sent, result.Outcome);
        Assert.Equal("s***@example.com", result.MaskedEmail);
        var seen = Assert.Single(Fake.Invitations);
        Assert.Equal(InvitedAddress, seen.Email);
        Assert.Equal("/invite/" + Code, seen.ReturnPath);
        Assert.Equal(ends, seen.ExpiresAt);
    }

    [Fact]
    public async Task AnEmailInvitation_IsCutToTuvimaIdsFourteenDayLimit()
    {
        await _world.LinkAsync();

        var result = await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(30));

        Assert.Equal(TuvimaIdInvitationOutcomes.Sent, result.Outcome);
        Assert.True(Assert.Single(Fake.Invitations).ExpiresAt <= _world.Clock.GetUtcNow().AddDays(14).AddSeconds(1));
        Assert.True(result.ExpiresAt <= _world.Clock.GetUtcNow().AddDays(14).AddSeconds(1));
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("Sam <sam@example.com>")]
    [InlineData("a@example.com, b@example.com")]
    [InlineData("")]
    public async Task AnInvitationAddressThatIsNotOneMailbox_IsRefused_AndNothingIsSent(string address)
    {
        await _world.LinkAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Invitations().SendAsync(address, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(7)));

        Assert.Empty(Fake.Invitations);
    }

    [Fact]
    public async Task WhenTuvimaIdsLimitIsReached_TheAnswerSaysSo_WithWhenToTryAgain()
    {
        await _world.LinkAsync();
        Fake.InviteLimitRetryAfterSeconds = 120;

        var result = await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(7));

        Assert.Equal(TuvimaIdInvitationOutcomes.LimitReached, result.Outcome);
        Assert.Equal(120, result.RetryAfterSeconds);
        Assert.Null(result.MaskedEmail);
    }

    [Fact]
    public async Task WhenTuvimaIdRefusesTheInvitation_TheAnswerIsRejected()
    {
        await _world.LinkAsync();
        Fake.RefuseInvitations = true;

        var result = await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(7));

        Assert.Equal(TuvimaIdInvitationOutcomes.Rejected, result.Outcome);
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_TheAnswerIsUnreachable()
    {
        await _world.LinkAsync();
        _world.Network.Intercept = _ => throw new HttpRequestException("down");

        var result = await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(7));

        Assert.Equal(TuvimaIdInvitationOutcomes.Unreachable, result.Outcome);
    }

    [Fact]
    public async Task WhileNotLinked_NothingIsSentAnywhere()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy, enabled: false);
        var invitations = new TuvimaIdEmailInvitations(world.ServerClient, world.Clock, NullLogger<TuvimaIdEmailInvitations>.Instance);

        var result = await invitations.SendAsync(InvitedAddress, "/invite/" + Code, world.Clock.GetUtcNow().AddDays(7));

        Assert.NotEqual(TuvimaIdInvitationOutcomes.Sent, result.Outcome);
        Assert.Equal(0, spy.Count);
    }

    [Fact]
    public async Task TheAddress_IsNeverWrittenToTheLog_WhateverTheOutcome()
    {
        await _world.LinkAsync();
        await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(7));
        Fake.RefuseInvitations = true;
        await Invitations().SendAsync(InvitedAddress, "/invite/" + Code, _world.Clock.GetUtcNow().AddDays(7));

        Assert.All(_inviteLog.Messages, message => Assert.DoesNotContain("example.com", message, StringComparison.OrdinalIgnoreCase));
    }

    // ---- a profile's name sent to Tuvima ID -------------------------------------------------------------------------------------------

    private sealed record NamedPerson(SeededPerson Person, Guid ProfileId);

    private async Task<NamedPerson> LinkedPersonAsync(string name)
    {
        await _world.LinkAsync();
        var clientId = await _world.ClientIdAsync();
        var begun = await _world.SignIn.BeginAsync(new TuvimaIdSignInStart("sign_in", TuvimaIdWorld.HomeOrigin, "/read", "First name", null, null));
        Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1"));
        var subject = FakeTuvimaId.SubjectFor(clientId, "p1");

        var person = TuvimaIdPeopleSeed.Seed(_world, subject);
        using var connection = _world.Database.CreateConnection();
        var profileId = connection.ExecuteScalar<Guid>("SELECT profile_id FROM accounts WHERE id = @AccountId;", new { person.AccountId });
        connection.Execute(
            "UPDATE profiles SET display_name = @name WHERE id = @profileId;" +
            "UPDATE account_external_logins SET linked_profile_id = @profileId WHERE id = @ExternalLoginId;",
            new { name, profileId, person.ExternalLoginId });
        return new NamedPerson(person, profileId);
    }

    private TuvimaIdNameSync NameSync()
    {
        var accounts = new AccountRepository(_world.Database);
        return new TuvimaIdNameSync(
            accounts, new AccountExternalLoginRepository(_world.Database), new TuvimaIdProfileHints(accounts, new ProfileRepository(_world.Database)),
            _world.ServerClient, _world.Configuration, _nameLog);
    }

    private void Rename(Guid profileId, string name)
    {
        using var connection = _world.Database.CreateConnection();
        connection.Execute("UPDATE profiles SET display_name = @name WHERE id = @profileId;", new { name, profileId });
    }

    private static async Task<bool> BecomesTrueAsync(Func<bool> check)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (check())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return check();
    }

    [Fact]
    public async Task RenamingTheLinkedProfile_SendsItsNewNameToTuvimaId()
    {
        var linked = await LinkedPersonAsync("Sam");
        Rename(linked.ProfileId, "Samantha");

        await NameSync().SyncProfileAsync(linked.ProfileId);

        Assert.Equal("Samantha", Fake.PersonNameOf(linked.Person.Subject));
        Assert.Contains(Fake.Requests, request => request.Method == "PUT" && request.Path == $"/api/servers/me/people/{Uri.EscapeDataString(linked.Person.Subject)}");
    }

    [Fact]
    public async Task RenamingAnotherProfileOfTheHousehold_SendsNothing()
    {
        var linked = await LinkedPersonAsync("Sam");
        var another = TuvimaIdPeopleSeed.SwitchSessionToAnotherProfile(_world, linked.Person.TuvimaSessionId);
        Rename(another, "Kid renamed");
        var before = Fake.Requests.Count(request => request.Method == "PUT");

        await NameSync().SyncProfileAsync(another);

        Assert.Equal(before, Fake.Requests.Count(request => request.Method == "PUT"));
    }

    [Fact]
    public async Task TheSignInHeal_SendsNothing_WhenTuvimaIdAlreadyHoldsTheSameName()
    {
        var linked = await LinkedPersonAsync("Sam");
        var before = Fake.Requests.Count(request => request.Method == "PUT");

        await NameSync().SyncIfDifferentAsync(linked.Person.AccountId, FakeTuvimaId.Issuer.AbsoluteUri, linked.Person.Subject, "Sam");

        Assert.Equal(before, Fake.Requests.Count(request => request.Method == "PUT"));
    }

    [Fact]
    public async Task TheSignInHeal_SendsTheCurrentName_WhenTuvimaIdHoldsAnOldOne()
    {
        var linked = await LinkedPersonAsync("Samantha");

        await NameSync().SyncIfDifferentAsync(linked.Person.AccountId, FakeTuvimaId.Issuer.AbsoluteUri, linked.Person.Subject, "Sam");

        Assert.Equal("Samantha", Fake.PersonNameOf(linked.Person.Subject));
    }

    [Fact]
    public async Task ARename_ReturnsAtOnce_AndTheNameIsSentInTheBackground()
    {
        var linked = await LinkedPersonAsync("Sam");
        Rename(linked.ProfileId, "Samantha");
        using var gate = new ManualResetEventSlim();
        _world.Network.Intercept = request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                gate.Wait(TimeSpan.FromSeconds(10));
            }

            return null;
        };

        var listener = NameSync();
        var returned = listener.ProfileNameChangedAsync(linked.ProfileId);

        Assert.True(returned.IsCompletedSuccessfully); // the rename did not wait for Tuvima ID
        gate.Set();
        Assert.True(await BecomesTrueAsync(() => Fake.PersonNameOf(linked.Person.Subject) == "Samantha"));
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_ARenameStillWorks_AndTheFailureIsLogged()
    {
        var linked = await LinkedPersonAsync("Sam");
        Rename(linked.ProfileId, "Samantha");
        _world.Network.Intercept = _ => throw new HttpRequestException("down");

        await NameSync().ProfileNameChangedAsync(linked.ProfileId);

        Assert.True(await BecomesTrueAsync(() => _nameLog.Messages.Any(message => message.StartsWith("Warning:", StringComparison.Ordinal))));
        Assert.DoesNotContain(_nameLog.Messages, message => message.Contains(linked.Person.Subject, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhileNotLinked_ARenameSendsNothingAnywhere()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy, enabled: false);
        var accounts = new AccountRepository(world.Database);
        var sync = new TuvimaIdNameSync(
            accounts, new AccountExternalLoginRepository(world.Database), new TuvimaIdProfileHints(accounts, new ProfileRepository(world.Database)),
            world.ServerClient, world.Configuration, NullLogger<TuvimaIdNameSync>.Instance);
        var person = TuvimaIdPeopleSeed.Seed(world);
        using var connection = world.Database.CreateConnection();
        var profileId = connection.ExecuteScalar<Guid>("SELECT profile_id FROM accounts WHERE id = @AccountId;", new { person.AccountId });

        await sync.SyncProfileAsync(profileId);

        Assert.Equal(0, spy.Count);
    }

    [Theory]
    [InlineData("  Sam  ", "Sam")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void ANameSentToTuvimaId_IsTrimmed_AndNothingIsSentForABlankOne(string name, string? expected) =>
        Assert.Equal(expected, TuvimaIdProfileHints.ClampName(name));

    [Fact]
    public void ALongName_IsCutToTuvimaIdsLimit_WithoutSplittingACharacter()
    {
        var name = new string('a', 39) + "\U0001F600\U0001F600";

        var clamped = TuvimaIdProfileHints.ClampName(name)!;

        Assert.True(clamped.Length <= TuvimaIdProfileHints.MaxNameLength);
        Assert.False(char.IsHighSurrogate(clamped[^1]));
    }

    // ---- the sign-in page's plain answer -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileNotLinked_TuvimaIdSignInIsNotAvailable()
    {
        var availability = new TuvimaIdAvailability(_world.Links, _world.Plan, _world.Sync);

        var answer = await availability.GetSignInAsync();

        Assert.False(answer.Available);
        Assert.Null(answer.Notice);
    }

    [Fact]
    public async Task WhenLinkedAndThePlanAllowsIt_TuvimaIdSignInIsAvailable()
    {
        await _world.LinkWithSignedProofsAsync();
        var availability = new TuvimaIdAvailability(_world.Links, _world.Plan, _world.Sync);

        var answer = await availability.GetSignInAsync();

        Assert.True(answer.Available);
        Assert.Null(answer.Notice);
    }

    [Fact]
    public async Task WhenThePlanIsPaused_TuvimaIdSignInIsNotAvailable()
    {
        await _world.LinkWithSignedProofsAsync(fake => fake.PlanStatus = "paused");
        var availability = new TuvimaIdAvailability(_world.Links, _world.Plan, _world.Sync);

        Assert.False((await availability.GetSignInAsync()).Available);
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_TheAnswerCarriesTheUnreachableNotice_WithoutAskingTuvimaId()
    {
        await _world.LinkWithSignedProofsAsync();
        _world.Network.Intercept = _ => throw new HttpRequestException("down");
        _world.Clock.Advance(TimeSpan.FromMinutes(20));
        await _world.Sync.RunDueWorkAsync();
        var availability = new TuvimaIdAvailability(_world.Links, _world.Plan, _world.Sync);
        var before = Fake.Requests.Count;

        var answer = await availability.GetSignInAsync();

        Assert.True(answer.Available);
        Assert.Equal(TuvimaIdAvailabilityNotices.Unreachable, answer.Notice);
        Assert.Equal(before, Fake.Requests.Count);
    }

    /// <summary>A hand-written logger that keeps what it was told, as "Level: message".</summary>
    private sealed class LogSpy<T> : ILogger<T>
    {
        private readonly object _gate = new();
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_gate)
                {
                    return _messages.ToArray();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
            {
                _messages.Add($"{logLevel}: {formatter(state, exception)} {exception?.Message}");
            }
        }
    }
}
