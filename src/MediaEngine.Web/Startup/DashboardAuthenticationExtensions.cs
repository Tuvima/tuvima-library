using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace MediaEngine.Web.Startup;

/// <summary>
/// How people sign in to the Dashboard: the cookie, the optional outside sign-in providers, the rule that every address needs a
/// signed-in person except the few that open the page, and the open-screen re-check. Called from <c>Program.cs</c>.
/// </summary>
public static class DashboardAuthenticationExtensions
{
    /// <summary>Returns the outside sign-in providers that were registered (empty when none are set up).</summary>
    public static IReadOnlyList<RegisteredExternalAuthProvider> AddDashboardAuthentication(
        this IServiceCollection collection,
        DashboardConfigurationReader dashboardConfig)
    {
        var authSettings = dashboardConfig.LoadCore().Auth;
        collection.AddSingleton<PasswordResetEmailSender>();
        var externalSignInAllowed =
            !string.Equals(authSettings.Mode, "Local", StringComparison.OrdinalIgnoreCase);
        var configuredExternalProviders = externalSignInAllowed
            ? authSettings.ExternalProviders.Where(provider => provider.Enabled).ToArray()
            : [];
        var ssoEnabled = configuredExternalProviders.Length > 0;
        collection.AddSingleton(new DashboardAuthUiOptions(ssoEnabled));
        collection.AddSingleton(new RegisteredExternalProvidersSnapshot(configuredExternalProviders));
        collection.AddScoped<DashboardCookieEvents>();
        var authentication = collection
            .AddAuthentication(options =>
            {
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            })
            .AddCookie(options =>
            {
                options.Cookie.Name = "Tuvima.Auth";
                options.Cookie.HttpOnly = true;
                options.Cookie.IsEssential = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.LoginPath = "/auth/login";
                options.AccessDeniedPath = "/auth/denied";
                options.SlidingExpiration = true;
                options.ExpireTimeSpan = TimeSpan.FromHours(12);
                options.EventsType = typeof(DashboardCookieEvents);
            });

        var registeredExternalProviders = authentication.AddTuvimaExternalProviders(configuredExternalProviders);
        collection.AddSingleton<IReadOnlyList<RegisteredExternalAuthProvider>>(registeredExternalProviders);

        collection.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAssertion(context =>
                {
                    if (context.User.Identity?.IsAuthenticated == true)
                    {
                        return true;
                    }

                    if (context.Resource is not HttpContext http)
                    {
                        return false;
                    }

                    var path = http.Request.Path;
                    return path.StartsWithSegments("/setup")
                        || path.StartsWithSegments("/_blazor")
                        || path.StartsWithSegments("/_framework")
                        || path.StartsWithSegments("/_content")
                        || path.StartsWithSegments("/assets")
                        || path.StartsWithSegments("/js")
                        || path.StartsWithSegments("/app.css")
                        || path.StartsWithSegments("/MediaEngine.Web.styles.css")
                        || path.StartsWithSegments("/favicon");
                })
                .Build();
        });
        collection.AddCascadingAuthenticationState();
        // Open screens re-check their sign-in every minute and can be closed at once after a big access change.
        collection.AddSingleton<OpenScreenRegistry>();
        collection.AddScoped<AuthenticationStateProvider, SessionRevalidatingAuthenticationStateProvider>();
        collection.AddScoped<CircuitHandler, OpenScreenCircuitHandler>();

        return registeredExternalProviders;
    }
}
