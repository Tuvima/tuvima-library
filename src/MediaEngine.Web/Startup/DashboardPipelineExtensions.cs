using System.Globalization;
using System.Text.Json;
using MediaEngine.Contracts.Startup;
using MediaEngine.Web.Endpoints;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;

namespace MediaEngine.Web.Startup;

/// <summary>
/// The Dashboard's request pipeline and its routes, in the one order they have always had. <c>Program.cs</c> calls
/// <see cref="UseDashboardPipeline"/> after the app is built, then <see cref="MapDashboardEndpoints"/>.
/// </summary>
public static class DashboardPipelineExtensions
{
    public static WebApplication UseDashboardPipeline(
        this WebApplication app,
        int? proxyPort,
        MediaEngine.Domain.Configuration.NetworkSettings networkSettings)
    {
        app.Lifetime.ApplicationStarted.Register(() => DetailJsonWarmup.Schedule(
            JsonSerializerOptions.Web, app.Lifetime.ApplicationStopping,
            ex => app.Logger.LogWarning(ex, "Could not prepare detail JSON")));

        if (proxyPort is null
            && (networkSettings.Remote.TrustedProxies.Count > 0 || networkSettings.Remote.TrustedProxyNetworks.Count > 0))
        {
            app.Logger.LogWarning(
                "Trusted proxies are configured but no proxy port is set (remote.proxy_port). Forwarded headers are ignored " +
                "on the main port, so point the reverse proxy at a proxy port or its visitors will look like one shared address " +
                "(the reverse proxy's own).");
        }

        // Forwarded scheme/client information must be established before HSTS,
        // redirection, authentication, and URL generation. Forwarded headers are honoured
        // only on the dedicated proxy port (remote.proxy_port), from loopback plus the
        // explicitly configured proxy addresses/networks; the main port ignores them.
        app.UseForwardedHeadersOnProxyPort(proxyPort);
        app.UseHostAllowList();
        // Packaged TV apps (null or app-scheme origin) may call the app door cross-origin; nothing else gets CORS.
        app.UseNativeAppCors();
        app.UseWebSockets();
        app.UseResponseCompression();
        if (app.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TUVIMA_HOME_MEDIA_QA")))
        {
            app.UseMiddleware<MediaEngine.Web.Services.HomeMediaQaTextMiddleware>();
        }

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error", createScopeForErrors: true);
            app.UseHsts();
        }

        app.UseStatusCodePagesExceptDoors("/not-found");
        app.UseHttpsRedirection();
        app.UseRequestLocalization();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<PasswordChangeRedirectMiddleware>();
        app.UseAntiforgery();

        return app;
    }

    public static WebApplication MapDashboardEndpoints(
        this WebApplication app,
        IReadOnlyList<CultureInfo> supportedCultures,
        IReadOnlyList<RegisteredExternalAuthProvider> registeredExternalProviders)
    {
        app.MapFaviconIco();
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
        }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("readiness"),
            ResponseWriter = async (context, report) =>
            {
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync(report.Status.ToString().ToLowerInvariant());
            },
        }).AllowAnonymous();

        app.MapGet("/_tuvima/remote-probe", (HttpContext context, string? nonce) => Results.Ok(new
        {
            product = "Tuvima Library",
            nonce = nonce ?? string.Empty,
            secure = context.Request.IsHttps,
        })).AllowAnonymous();

        // ── Culture cookie setter ─────────────────────────────────────────────────────
        // Sets the ASP.NET Core culture cookie and redirects back to the requested page.
        // Called by the Dashboard layout via forceLoad navigation after saving a new language.
        app.MapGet("/culture/set", (string culture, string redirectUri, HttpContext ctx) =>
        {
            if (supportedCultures.Any(c => string.Equals(c.Name, culture, StringComparison.OrdinalIgnoreCase)))
            {
                ctx.Response.Cookies.Append(
                    CookieRequestCultureProvider.DefaultCookieName,
                    CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                    new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true });
            }
            return Results.Redirect(redirectUri);
        }).AllowAnonymous();
        app.MapEngineProxyRoutes();

        app.MapEngineBookProxy();
        app.MapImportUploadRelay();
        app.MapViewMediaProxy();

        app.MapDashboardAuthenticationEndpoints(registeredExternalProviders);
        app.MapClientApiEdge();
        app.MapCastReceiverRelay();

        if (registeredExternalProviders.Count > 0)
        {
            app.MapGet("/auth/external/{providerId}", (string providerId, string? returnUrl) =>
                {
                    var provider = registeredExternalProviders.FirstOrDefault(
                        candidate => candidate.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
                    if (provider is null)
                    {
                        return Results.NotFound();
                    }

                    var safeReturnUrl = !string.IsNullOrWhiteSpace(returnUrl)
                        && returnUrl.StartsWith('/')
                        && !returnUrl.StartsWith("//", StringComparison.Ordinal)
                            ? returnUrl
                            : "/";
                    return Results.Challenge(
                        new Microsoft.AspNetCore.Authentication.AuthenticationProperties { RedirectUri = safeReturnUrl },
                        [provider.AuthenticationScheme]);
                })
                .AllowAnonymous();
        }

        return app;
    }
}
