using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Tests;

public sealed class SignInPageMethodsTests
{
    private static readonly RegisteredExternalAuthProvider[] Registered =
    [
        new("household-sso", "Household sign-in", "oidc", "Tuvima.External.household-sso", "/signin-tuvima-household-sso"),
        new("other", "Other provider", "oidc", "Tuvima.External.other", "/signin-tuvima-other"),
    ];

    private static string Page(SignInMethodsResponse? methods, bool atPublicOrigin = true) =>
        DashboardAuthenticationEndpoints.LoginPage(
            "token", methods, Registered, "11111111-2222-3333-4444-555555555555", "/", atPublicOrigin);

    [Fact]
    public void PasskeyButton_IsAbsentWhenTheEngineSaysNo_EvenAtThePublicOrigin()
    {
        var html = Page(new SignInMethodsResponse(true, false, [], true));

        Assert.DoesNotContain("id=\"passkey-login\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", html);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void PasskeyButton_NeedsBothTheEngineAndThePublicOrigin(bool atPublicOrigin, bool expected)
    {
        var html = Page(new SignInMethodsResponse(true, true, [], true), atPublicOrigin);

        Assert.Equal(expected, html.Contains("id=\"passkey-login\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ProviderButtons_AreShownOnlyForProvidersTheEngineAllowsHere()
    {
        var html = Page(new SignInMethodsResponse(
            true, false, [new AccountExternalProviderResponse("household-sso", "Household sign-in")], true));

        Assert.Contains("/auth/external/household-sso", html);
        Assert.DoesNotContain("/auth/external/other", html);
    }

    [Fact]
    public void InvitationLink_IsShownBelowTheForm()
    {
        var html = Page(new SignInMethodsResponse(true, false, [], true));

        Assert.Contains("Have an invitation code?", html);
        Assert.Contains("href=\"/auth/invite\"", html);
    }

    [Fact]
    public void PasswordForm_IsHiddenWhenPasswordSignInIsUnavailableHere()
    {
        var html = Page(new SignInMethodsResponse(false, false, [], true));

        Assert.DoesNotContain("name=\"password\"", html);
        Assert.Contains("Have an invitation code?", html);
    }

    // ---- Sign in with Tuvima ID (spec tuvima-id-sign-in, ID-WP6) ----

    private static SignInMethodsResponse WithTuvimaId(bool available, string? notice = null) =>
        new(true, false, [], true, new TuvimaIdSignInAvailability { Available = available, Notice = notice });

    [Fact]
    public void TuvimaIdButton_IsShownOnlyWhenTheEngineSaysItIsAvailable()
    {
        Assert.Contains("Sign in with Tuvima ID", Page(WithTuvimaId(true)), StringComparison.Ordinal);
        Assert.DoesNotContain("Tuvima ID", Page(WithTuvimaId(false)), StringComparison.Ordinal);
        Assert.DoesNotContain("Tuvima ID", Page(new SignInMethodsResponse(true, false, [], true)), StringComparison.Ordinal);
        Assert.DoesNotContain("Tuvima ID", Page(null), StringComparison.Ordinal);
    }

    [Fact]
    public void TuvimaIdButton_PostsToTheStartRoute_WithNothingToType_AndNoEmailField()
    {
        var html = Page(WithTuvimaId(true));

        var section = html[html.IndexOf("data-tuvima-id=\"available\"", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("</form>", StringComparison.Ordinal)];
        Assert.Contains("action=\"/auth/tuvima/start\"", section, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", section, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"email\"", section, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("name=\"email\"", section, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<input type=\"text\"", section, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("type=\"email\"", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WhenTuvimaIdCannotBeReached_TheButtonIsSwitchedOff_WithThePlainReason_AndPasswordSignInStillWorks()
    {
        var html = Page(WithTuvimaId(true, TuvimaIdAvailabilityNotices.Unreachable));

        Assert.Contains("data-tuvima-id=\"unreachable\"", html, StringComparison.Ordinal);
        Assert.Contains("<button type=\"button\" disabled", html, StringComparison.Ordinal);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(TuvimaIdMessages.Unreachable), html, StringComparison.Ordinal);
        Assert.DoesNotContain("action=\"/auth/tuvima/start\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TuvimaIdMessages_SayWhatToDoNext_InPlainWords()
    {
        Assert.Contains("Library sign-in", TuvimaIdMessages.Unreachable, StringComparison.Ordinal);
        Assert.Contains("Set a password first", TuvimaIdMessages.OutsideNeedsPassword, StringComparison.Ordinal);
        Assert.Contains("two-step", TuvimaIdMessages.AdministratorNeedsTwoStep, StringComparison.Ordinal);
        Assert.DoesNotContain("exception", TuvimaIdMessages.NeedsLinkAgain, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheInvitationPage_OffersTuvimaIdBesideThePassword_OnlyWhenAvailable()
    {
        var offered = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(new TuvimaIdSignInAvailability { Available = true }, "token", "WD5N8RB3CJ", null);
        var absent = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(new TuvimaIdSignInAvailability { Available = false }, "token", "WD5N8RB3CJ", null);

        Assert.Contains("name=\"purpose\" value=\"invitation\"", offered, StringComparison.Ordinal);
        Assert.Contains("name=\"code\" value=\"WD5N8RB3CJ\"", offered, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"email\"", offered, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("inviteRef", offered, StringComparison.Ordinal);
        Assert.Equal(string.Empty, absent);
        Assert.Equal(string.Empty, DashboardAuthenticationEndpoints.InviteTuvimaIdSection(null, "token", "WD5N8RB3CJ", null));
    }

    [Fact]
    public void AnEmailedInvitationsReference_IsPassedOnWhenPlain_AndNeverWhenItCouldBreakThePage()
    {
        var availability = new TuvimaIdSignInAvailability { Available = true };

        var plain = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(availability, "token", "WD5N8RB3CJ", "inv_abc-123");
        var hostile = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(availability, "token", "WD5N8RB3CJ", "\"><script>alert(1)</script>");

        Assert.Contains("name=\"inviteRef\" value=\"inv_abc-123\"", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("inviteRef", hostile, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", hostile, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTuvimaIdCannotBeReached_TheInvitationPageSwitchesItOff_AndKeepsThePassword()
    {
        var section = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(
            new TuvimaIdSignInAvailability { Available = true, Notice = TuvimaIdAvailabilityNotices.Unreachable }, "token", "WD5N8RB3CJ", null);

        Assert.Contains("disabled", section, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", section, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTheEngineCannotAnswer_OnlyPasswordSignInIsOffered()
    {
        var html = Page(null);

        Assert.Contains("name=\"password\"", html);
        Assert.DoesNotContain("id=\"passkey-login\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/auth/external/", html);
    }
}
