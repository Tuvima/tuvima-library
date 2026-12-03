using System.Net;
using Dapper;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Spec tuvima-id-sign-in, ID-WP4 (linking routes and name sync), the Application side: which profile an email names, what name goes to Tuvima ID and
/// when, the pass-through of the invited or typed profile on a sign-in, and asking Tuvima ID to email an invitation. Contract 3.4, 4.1, 4.3 and 7.2,
/// against the fake Tuvima ID.
/// </summary>
public sealed class TuvimaIdLinkingRoutesTests : IDisposable
{
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private FakeTuvimaId Fake => _world.Fake;

    private TuvimaIdProfileHints Hints => new(new AccountRepository(_world.Database), new ProfileRepository(_world.Database));

    private TuvimaIdNameSync NameSync() => new(
        new AccountRepository(_world.Database), new AccountExternalLoginRepository(_world.Database), Hints, _world.ServerClient, _world.Configuration,
        NullLogger<TuvimaIdNameSync>.Instance);

    private TuvimaIdEmailInvitations Invitations() => new(_world.ServerClient, _world.Clock, NullLogger<TuvimaIdEmailInvitations>.Instance);

    /// <summary>A local profile and account with an email (and optionally a Tuvima ID login for <paramref name="subject"/>).</summary>
    private (Guid AccountId, Guid ProfileId) SeedAccount(string email, string name, string? subject = null, bool enabled = true)
    {
        var accountId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var text = _world.Clock.GetUtcNow().ToString("O");
        using var connection = _world.Database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles (id, display_name, avatar_color, role, created_at) VALUES (@profileId, @name, '#000000', 'StandardUser', @text);" +
            "INSERT INTO accounts (id, email, normalized_email, is_enabled, created_at, updated_at, profile_id) VALUES (@accountId, @email, @normalized, @enabled, @text, @text, @profileId);",
            new { profileId, accountId, name, email, normalized = email.Trim().ToUpperInvariant(), enabled = enabled ? 1 : 0, text });
        if (subject is not null)
        {
            connection.Execute(
                "INSERT INTO account_external_logins (id, account_id, provider, issuer, subject, linked_at) VALUES (@id, @accountId, 'tuvima_id', @issuer, @subject, @text);",
                new { id = Guid.NewGuid(), accountId, issuer = FakeTuvimaId.Issuer.AbsoluteUri, subject, text });
        }

        return (accountId, profileId);
    }

    private void Rename(Guid profileId, string name)
    {
        using var connection = _world.Database.CreateConnection();
        connection.Execute("UPDATE profiles SET display_name = @name WHERE id = @profileId;", new { name, profileId });
    }

    /// <summary>Links the server and has a person sign in once, so Tuvima ID knows their private id; returns that id.</summary>
    private async Task<string> SignedInSubjectAsync(string personId = "p1", string? profileName = null)
    {
        await _world.LinkAsync();
        var begun = await _world.SignIn.BeginAsync(new TuvimaIdSignInStart("sign_in", TuvimaIdWorld.HomeOrigin, "/", null, profileName, null, null));
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, begun.Outcome);
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson(personId, "sam@example.com"));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        var completed = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, begun.BrowserBinding!);
        return completed.Verified!.Subject;
    }

    private int PersonCalls => Fake.Requests.Count(request => request.Method == "PUT" && request.Path.Contains("/people/", StringComparison.Ordinal));

    // ---- which profile an email names ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnEmail_NamesTheProfileThatHoldsIt_WhateverTheCaseOrSpaces()
    {
        var sam = SeedAccount("Sam@Example.com", "Sam");

        var hint = await Hints.ForEmailAsync("  sam@EXAMPLE.com ");

        Assert.NotNull(hint);
        Assert.Equal(sam.AccountId, hint.AccountId);
        Assert.Equal("Sam", hint.ProfileName);
    }

    [Theory]
    [InlineData("nobody@example.com")]
    [InlineData("not an email")]
    [InlineData("")]
    public async Task AnEmailNobodyHolds_OrThatIsNotAnEmail_NamesNoProfile(string typed)
    {
        SeedAccount("sam@example.com", "Sam");

        Assert.Null(await Hints.ForEmailAsync(typed));
    }

    [Fact]
    public async Task ADisabledAccount_IsNeverNamedByItsEmail()
    {
        SeedAccount("gone@example.com", "Gone", enabled: false);

        Assert.Null(await Hints.ForEmailAsync("gone@example.com"));
    }

    [Theory]
    [InlineData("x <victim@home.lan>")]
    [InlineData("\"Victim\" <victim@home.lan>")]
    [InlineData("victim@home.lan, other@home.lan")]
    public async Task AnAddressWrittenWithADisplayNameOrAList_IsNeverMatched_AndNeverPassedOn(string typed)
    {
        SeedAccount("victim@home.lan", "Victim");

        Assert.Null(TuvimaIdProfileHints.PlainAddress(typed));
        Assert.Null(await Hints.ForEmailAsync(typed));
    }

    [Fact]
    public void APlainAddress_IsPassedOnExactlyAsTyped_ApartFromSurroundingSpaces()
    {
        Assert.Equal("Sam@Example.com", TuvimaIdProfileHints.PlainAddress("  Sam@Example.com "));
        Assert.Null(TuvimaIdProfileHints.PlainAddress(null));
        Assert.Null(TuvimaIdProfileHints.PlainAddress("   "));
    }

    [Fact]
    public void AProfileName_IsCutToTuvimaIdsFortyCharacters_WithoutSplittingACharacter()
    {
        var clamped = TuvimaIdProfileHints.ClampName(new string('a', 38) + "😀😀");

        Assert.NotNull(clamped);
        Assert.True(clamped.Length <= 40);
        Assert.False(char.IsHighSurrogate(clamped[^1]));
        Assert.Null(TuvimaIdProfileHints.ClampName("  \t "));
        Assert.Equal("Sam", TuvimaIdProfileHints.ClampName("  Sam\n"));
    }

    [Fact]
    public void AnEmailShownNextToAnInvitation_IsMasked()
    {
        Assert.Equal("s***@example.com", TuvimaIdProfileHints.MaskEmail(" sam@example.com "));
        Assert.Equal("***", TuvimaIdProfileHints.MaskEmail("nonsense"));
    }

    // ---- what the sign-in carries to the answer --------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASignInThatNamedAProfileByEmail_BringsThatProfileBackWithTheAnswer()
    {
        await _world.LinkAsync();
        var sam = SeedAccount("sam@example.com", "Sam");
        var start = new TuvimaIdSignInStart("sign_in", TuvimaIdWorld.HomeOrigin, "/read", "sam@example.com", null, null, null, sam.AccountId);
        var begun = await _world.SignIn.BeginAsync(start);
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", "sam@example.com"));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);

        var completed = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, begun.BrowserBinding!);

        var verified = completed.Verified!;
        Assert.Equal(sam.AccountId, verified.EmailAccountId);
        Assert.True(verified.EmailMatch);
        Assert.Null(verified.InvitationCode);
        Assert.DoesNotContain(Fake.PushedRequests, pushed => pushed.ContainsKey("tuvima_profile_name"));
    }

    [Fact]
    public async Task AnInvitationSignIn_SendsTheInvitedEmailAndName_AndKeepsTheCodeOnlyForTheTicket()
    {
        await _world.LinkAsync();
        var invited = SeedAccount("sam@example.com", "Sam");
        var start = new TuvimaIdSignInStart("invitation", TuvimaIdWorld.HomeOrigin, "/", "sam@example.com", "Sam", null, null, invited.AccountId, "ABCDE-FGHIJ");
        var begun = await _world.SignIn.BeginAsync(start);

        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, begun.Outcome);
        var pushed = Assert.Single(Fake.PushedRequests);
        Assert.Equal("sam@example.com", pushed["tuvima_email_check"]);
        Assert.Equal("Sam", pushed["tuvima_profile_name"]);
        Assert.DoesNotContain("ABCDE", begun.AuthorizationUrl!, StringComparison.Ordinal);
        Assert.DoesNotContain(Fake.Requests, request => request.Form.Values.Any(value => value.Contains("ABCDE", StringComparison.Ordinal)));
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", "sam@example.com"));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        var completed = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, begun.BrowserBinding!);
        Assert.Equal("ABCDE-FGHIJ", completed.Verified!.InvitationCode);
        Assert.Equal(invited.AccountId, completed.Verified.EmailAccountId);
    }

    [Fact]
    public async Task AnInvitationSignIn_WithoutACode_IsABadRequest_AndNothingIsPushed()
    {
        await _world.LinkAsync();

        var begun = await _world.SignIn.BeginAsync(new TuvimaIdSignInStart("invitation", TuvimaIdWorld.HomeOrigin, "/", "sam@example.com", "Sam", null, null));

        Assert.Equal(TuvimaIdSignInBeginOutcomes.BadRequest, begun.Outcome);
        Assert.Empty(Fake.PushedRequests);
    }

    // ---- name sync (contract 3.4) -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ARenamedProfile_TellsTuvimaIdTheNewName_ForEveryPersonLinkedToIt()
    {
        var subject = await SignedInSubjectAsync();
        var sam = SeedAccount("sam@example.com", "Sam", subject);
        Rename(sam.ProfileId, "Samantha");

        await NameSync().SyncProfileAsync(sam.ProfileId);

        Assert.Equal("Samantha", Fake.PersonNameOf(subject));
        var call = Assert.Single(Fake.Requests, request => request.Method == "PUT" && request.Path.Contains("/people/", StringComparison.Ordinal));
        Assert.True(call.HadBearer);
        Assert.DoesNotContain("sam@example.com", call.Body ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ARenameHandedToTheListener_ReturnsAtOnce_AndReachesTuvimaIdInTheBackground()
    {
        var subject = await SignedInSubjectAsync();
        var sam = SeedAccount("sam@example.com", "Sam", subject);
        Rename(sam.ProfileId, "Samantha");

        await NameSync().ProfileNameChangedAsync(sam.ProfileId);

        for (var attempt = 0; attempt < 100 && Fake.PersonNameOf(subject) != "Samantha"; attempt++)
        {
            await Task.Delay(50);
        }

        Assert.Equal("Samantha", Fake.PersonNameOf(subject));
    }

    [Fact]
    public async Task ARenamedProfile_NobodyLinked_SendsNothing()
    {
        await _world.LinkAsync();
        var sam = SeedAccount("sam@example.com", "Sam");
        var before = Fake.Requests.Count;

        await NameSync().SyncProfileAsync(sam.ProfileId);

        Assert.Equal(before, Fake.Requests.Count);
    }

    [Fact]
    public async Task ARenamedProfile_WhileTheServerIsNotLinked_SendsNothingAtAll()
    {
        var sam = SeedAccount("sam@example.com", "Sam", "some-subject");

        await NameSync().SyncProfileAsync(sam.ProfileId);

        Assert.Empty(Fake.Requests);
    }

    [Fact]
    public async Task AProfileNameLongerThanFortyCharacters_IsSentCut_NotRefused()
    {
        var subject = await SignedInSubjectAsync();
        var sam = SeedAccount("sam@example.com", "Sam", subject);
        Rename(sam.ProfileId, new string('x', 50));

        await NameSync().SyncProfileAsync(sam.ProfileId);

        Assert.Equal(new string('x', 40), Fake.PersonNameOf(subject));
    }

    [Fact]
    public async Task APersonTuvimaIdDoesNotKnow_DoesNotMakeTheRenameFail()
    {
        await _world.LinkAsync();
        var sam = SeedAccount("sam@example.com", "Sam", "a-subject-that-never-signed-in");
        Rename(sam.ProfileId, "Samantha");

        await NameSync().SyncProfileAsync(sam.ProfileId);

        Assert.Equal(1, PersonCalls);
        Assert.Null(Fake.PersonNameOf("a-subject-that-never-signed-in"));
    }

    [Fact]
    public async Task ARenameWhileTuvimaIdIsDown_DoesNotFail_AndTheNextSignInPutsItRight()
    {
        var subject = await SignedInSubjectAsync(profileName: "Sam");
        var sam = SeedAccount("sam@example.com", "Sam", subject);
        Rename(sam.ProfileId, "Samantha");
        _world.Network.Intercept = request => request.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;

        await NameSync().SyncProfileAsync(sam.ProfileId);

        Assert.Equal("Sam", Fake.PersonNameOf(subject));
        _world.Network.Intercept = null;

        // The next sign-in's ID token says Tuvima ID still holds "Sam", so the profile's current name is sent for that one person.
        await NameSync().SyncIfDifferentAsync(sam.AccountId, FakeTuvimaId.Issuer.AbsoluteUri, subject, "Sam");

        Assert.Equal("Samantha", Fake.PersonNameOf(subject));
    }

    [Fact]
    public async Task ASignInWhoseNameIsAlreadyRight_SendsNoNameCall()
    {
        var subject = await SignedInSubjectAsync(profileName: "Sam");
        var sam = SeedAccount("sam@example.com", "Sam", subject);

        await NameSync().SyncIfDifferentAsync(sam.AccountId, FakeTuvimaId.Issuer.AbsoluteUri, subject, "Sam");

        Assert.Equal(0, PersonCalls);
    }

    [Fact]
    public async Task ANameForAnotherIssuer_IsNeverSent()
    {
        var subject = await SignedInSubjectAsync();
        var sam = SeedAccount("sam@example.com", "Sam", subject);

        await NameSync().SyncIfDifferentAsync(sam.AccountId, "https://someone-else.test/", subject, null);

        Assert.Equal(0, PersonCalls);
    }

    // ---- an invitation emailed through Tuvima ID (contract 7.2, spec A7 and A11) -----------------------------------------------------------

    [Fact]
    public async Task AnEmailInvitation_IsSentToTuvimaId_WithTheReturnPath_AndShownMasked()
    {
        await _world.LinkAsync();

        var result = await Invitations().SendAsync("sam@example.com", "/invite/ABCDE-FGHIJ", _world.Clock.GetUtcNow().AddDays(7));

        Assert.Equal(TuvimaIdInvitationOutcomes.Sent, result.Outcome);
        Assert.Equal("s***@example.com", result.MaskedEmail);
        var sent = Assert.Single(Fake.Invitations);
        Assert.Equal("sam@example.com", sent.Email);
        Assert.Equal("/invite/ABCDE-FGHIJ", sent.ReturnPath);
        Assert.DoesNotContain("sam@example.com", System.Text.Json.JsonSerializer.Serialize(result), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnEmailInvitation_IsCutToFourteenDays()
    {
        await _world.LinkAsync();

        var result = await Invitations().SendAsync("sam@example.com", "/invite/ABCDE-FGHIJ", _world.Clock.GetUtcNow().AddDays(40));

        Assert.Equal(TuvimaIdInvitationOutcomes.Sent, result.Outcome);
        Assert.True(Assert.Single(Fake.Invitations).ExpiresAt <= _world.Clock.GetUtcNow().AddDays(14).AddSeconds(1));
    }

    [Fact]
    public async Task AnEmailInvitation_WhileNotLinked_SendsNothing_AndSaysShareTheLinkInstead()
    {
        var result = await Invitations().SendAsync("sam@example.com", "/invite/ABCDE-FGHIJ", _world.Clock.GetUtcNow().AddDays(7));

        Assert.Equal(TuvimaIdInvitationOutcomes.NotLinked, result.Outcome);
        Assert.Contains("link or code", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Fake.Requests);
    }

    [Fact]
    public async Task AnEmailInvitation_WhenTuvimaIdUnlinkedTheServer_SaysSo()
    {
        await _world.LinkAsync();
        Fake.UnlinkOnTuvimaSide(await _world.ClientIdAsync());

        var result = await Invitations().SendAsync("sam@example.com", "/invite/ABCDE-FGHIJ", _world.Clock.GetUtcNow().AddDays(7));

        Assert.Equal(TuvimaIdInvitationOutcomes.UnlinkedByTuvimaId, result.Outcome);
    }

    [Fact]
    public async Task AnEmailInvitation_OverTuvimaIdsLimit_SaysWhenToTryAgain()
    {
        await _world.LinkAsync();
        Fake.InviteLimitRetryAfterSeconds = 3600;

        var result = await Invitations().SendAsync("sam@example.com", "/invite/ABCDE-FGHIJ", _world.Clock.GetUtcNow().AddDays(7));

        Assert.Equal(TuvimaIdInvitationOutcomes.LimitReached, result.Outcome);
        Assert.Equal(3600, result.RetryAfterSeconds);
        Assert.Null(result.MaskedEmail);
    }

    [Fact]
    public async Task AnEmailInvitation_TuvimaIdRefuses_IsRejected_AndWhenItCannotBeReached_IsUnreachable()
    {
        await _world.LinkAsync();
        Fake.RefuseInvitations = true;

        Assert.Equal(TuvimaIdInvitationOutcomes.Rejected, (await Invitations().SendAsync("sam@example.com", "/invite/A", _world.Clock.GetUtcNow().AddDays(7))).Outcome);

        Fake.RefuseInvitations = false;
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath.EndsWith("/invitations", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        Assert.Equal(TuvimaIdInvitationOutcomes.Unreachable, (await Invitations().SendAsync("sam@example.com", "/invite/A", _world.Clock.GetUtcNow().AddDays(7))).Outcome);
    }
}
