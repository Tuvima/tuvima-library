using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The sign-in page and the invitation page offering Tuvima ID (spec tuvima-id-sign-in, ID-WP6; contract 10): nothing unless the Engine says it is on, the
/// "What's your email on this server?" question, and a switched-off button with its reason when Tuvima ID can't be reached.
/// </summary>
public sealed class TuvimaIdSignInPageTests
{
    private static string Page(TuvimaIdSignInAvailability? availability, string returnUrl = "/read") =>
        DashboardAuthenticationEndpoints.LoginPage(
            "anti-token", new SignInMethodsResponse(true, false, [], true, availability), [], "11111111-2222-3333-4444-555555555555", returnUrl, atPublicOrigin: true);

    [Fact]
    public void WhenTheEngineSaysNothingAboutTuvimaId_NoButtonAppears()
    {
        var html = Page(null);

        Assert.DoesNotContain("Tuvima ID", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/auth/tuvima/start", html, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTuvimaIdSignInIsNotAvailable_NoButtonAppears_AndNothingIsSaid()
    {
        var html = Page(new TuvimaIdSignInAvailability { Available = false });

        Assert.DoesNotContain("Tuvima ID", html, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenAvailable_TheButtonOpensTheEmailQuestion_AndPostsToTheStartAction_WithTheAntiforgeryTokenAndTheReturnPath()
    {
        var html = Page(new TuvimaIdSignInAvailability { Available = true });

        Assert.Contains("data-tuvima-id=\"available\"", html);
        Assert.Contains("Sign in with Tuvima ID", html);
        Assert.Contains("What's your email on this server?", html);
        Assert.Contains("action=\"/auth/tuvima/start\"", html);
        Assert.Contains("name=\"__RequestVerificationToken\" value=\"anti-token\"", html);
        Assert.Contains("name=\"returnUrl\" value=\"/read\"", html);
        Assert.Contains("name=\"email\"", html);
        Assert.Contains("only so it can check the address is yours", html);
    }

    [Fact]
    public void WhenAvailable_TheEmailGoesInTheFormBody_NeverInALink()
    {
        var html = Page(new TuvimaIdSignInAvailability { Available = true });

        Assert.Contains("<form method=\"post\" action=\"/auth/tuvima/start\">", html);
        Assert.DoesNotContain("/auth/tuvima/start?", html, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTuvimaIdCannotBeReached_TheButtonIsSwitchedOff_WithThePlainReason_AndNoForm()
    {
        var html = Page(new TuvimaIdSignInAvailability { Available = true, Notice = TuvimaIdAvailabilityNotices.Unreachable });

        Assert.Contains("data-tuvima-id=\"unreachable\"", html);
        Assert.Contains("<button type=\"button\" disabled", html);
        Assert.Contains("Tuvima ID can&#39;t be reached right now. Use your Library sign-in.", html);
        Assert.DoesNotContain("action=\"/auth/tuvima/start\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", html);
    }

    [Fact]
    public void TheLibraryPasswordFormIsStillThere_WhenTuvimaIdIsOffered()
    {
        var html = Page(new TuvimaIdSignInAvailability { Available = true });

        Assert.Contains("name=\"password\"", html);
    }

    [Fact]
    public void TheInvitationPageOffersTheTuvimaIdRoute_OnlyWhenAvailable_AndPostsTheCodeNotAnEmail()
    {
        var off = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(new TuvimaIdSignInAvailability(), "anti", "ABCDE-FGHIJ", "sam@example.com");
        var on = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(new TuvimaIdSignInAvailability { Available = true }, "anti", "ABCDE-FGHIJ", "sam@example.com");

        Assert.Equal(string.Empty, off);
        Assert.Contains("data-tuvima-id=\"invitation\"", on);
        Assert.Contains("name=\"purpose\" value=\"invitation\"", on);
        Assert.Contains("name=\"code\" value=\"ABCDE-FGHIJ\"", on);
        Assert.Contains("name=\"__RequestVerificationToken\" value=\"anti\"", on);
        Assert.DoesNotContain("name=\"email\"", on, StringComparison.Ordinal);
        Assert.Contains("only so it can check that address is yours", on);
    }

    [Fact]
    public void TheInvitationPage_WhenTuvimaIdCannotBeReached_ShowsASwitchedOffButton_AndTheReason()
    {
        var html = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(
            new TuvimaIdSignInAvailability { Available = true, Notice = TuvimaIdAvailabilityNotices.Unreachable }, "anti", "ABCDE-FGHIJ", "sam@example.com");

        Assert.Contains("disabled", html);
        Assert.Contains("Tuvima ID can&#39;t be reached right now. Use your Library sign-in.", html);
        Assert.DoesNotContain("/auth/tuvima/start", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheInvitationPage_OffersNothingWhenTheInvitationHasNoEmail()
    {
        var html = DashboardAuthenticationEndpoints.InviteTuvimaIdSection(new TuvimaIdSignInAvailability { Available = true }, "anti", "ABCDE-FGHIJ", " ");

        Assert.Equal(string.Empty, html);
    }
}
