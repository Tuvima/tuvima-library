using MediaEngine.Api.Middleware;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Vault;
using MediaEngine.Application.Vault;
using MediaEngine.Domain.Services;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
#if DEBUG
using MediaEngine.Api.DevSupport;
#endif

namespace MediaEngine.Api.DependencyInjection;

/// <summary>
/// The Engine's request pipeline in the one order it has always had: error answer, compression, cross-origin rules, rate limit,
/// sign-in, the profile and password steps, authorization, the live-update token, request tracking, the Vault gate, health
/// checks and the developer API page. <c>Program.cs</c> calls this just before mapping the Engine's actions.
/// SECURITY: the rate limiter must run before sign-in so credential floods are rejected before the first-party session or
/// API-key stores are consulted (<c>RateLimitingGuardrailTests</c>, <c>EngineSmokeGuardrailTests</c> pin the order).
/// </summary>
public static class EnginePipelineExtensions
{
    public static WebApplication UseEnginePipeline(this WebApplication app, bool useRealMediaProtection)
    {
        app.UseExceptionHandler(errorApp =>
        {
            errorApp.Run(async context =>
            {
                var feature = context.Features.Get<IExceptionHandlerFeature>();
                var traceId = context.TraceIdentifier;
                // Even in development an error never echoes its text for the Vault mode and Vault routes or when it spells a Vault location
                // (Videos spec D17, D33); the trace id leads to the technical log, which leaves such lines out too.
                var isDevelopment = app.Environment.IsDevelopment()
                    && !context.Request.Path.StartsWithSegments("/api/v1/nsfw", StringComparison.OrdinalIgnoreCase)
                    && !context.Request.Path.StartsWithSegments("/api/v1/vault", StringComparison.OrdinalIgnoreCase)
                    && !VaultLocationGuard.NamesVaultLocation(feature?.Error.ToString());
                var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
                {
                    Status = StatusCodes.Status500InternalServerError,
                    Title = "The Engine hit an unexpected error.",
                    Detail = isDevelopment
                        ? feature?.Error.Message
                        : "The request failed. Check Engine logs with the trace id for details.",
                    Instance = context.Request.Path,
                };
                problem.Extensions["traceId"] = traceId;

                app.Logger.LogError(feature?.Error, "Unhandled API exception for {Path} (trace {TraceId})",
                    context.Request.Path, traceId);

                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "application/problem+json";
                await context.Response.WriteAsJsonAsync(problem);
            });
        });
        app.UseResponseCompression();
        app.UseCors("BlazorWasm");
        // SECURITY: rate limiting must run before authentication so credential floods are
        // rejected before the first-party session or API-key stores are consulted.
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseMiddleware<PasswordChangeRequiredMiddleware>();
        app.UseMiddleware<ProfilePendingMiddleware>();
        app.UseAuthorization();
#if DEBUG
        if (useRealMediaProtection)
        {
            app.UseRealMediaProtection();
        }
#else
        _ = useRealMediaProtection;
#endif
        app.UseMiddleware<IntercomTokenAuthenticationMiddleware>();
        app.UseMiddleware<InteractiveRequestTrackingMiddleware>();
        // Vault routes answer "not found" to a locked caller before any query value or body is read (Videos spec D17).
        // A successful access change invalidates open View screens, even for a person who just lost access.
        app.Use(async (context, next) =>
        {
            await next(context);
            if (context.Response.StatusCode is < 200 or >= 300)
            {
                return;
            }

            var name = context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
            var gallery = name is "UpdateViewGalleryShares" or "DeleteViewGallery" or "RemoveViewGalleryItems";
            if (gallery || name is "UpdateViewProfilePolicy" or "ReplaceHouseholdLibraryAccess" or "SetProfileRoles"
                or "DeleteManagedProfile" or "UpdateLibraries" or "MutateLibrarySettings"
                or "UpdateViewProfileSource" or "DeleteViewProfileSource" or "CreateViewProfileSource"
                or "UpdateViewSharedSource" or "DeleteViewSharedSource" or "CreateViewSharedSource")
            {
                context.RequestServices.GetRequiredService<MediaEngine.Api.Services.LiveUpdateSender>()
                    .Publish(MediaEngine.Domain.SignalREvents.ViewAccessChanged, gallery);
            }
        });

        app.UseMiddleware<VaultGateMiddleware>();

        app.MapHealthChecks("/health").RequireAuthorization(AuthPolicies.Administrator);
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
        }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("readiness"),
            ResponseWriter = async (context, report) =>
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new
                {
                    status = report.Status.ToString().ToLowerInvariant(),
                    checked_at = DateTimeOffset.UtcNow,
                    checks = report.Entries.Select(entry => new
                    {
                        name = entry.Key,
                        status = entry.Value.Status.ToString().ToLowerInvariant(),
                        description = entry.Value.Description,
                        data = entry.Value.Data,
                    }),
                });
            },
        }).RequireAuthorization(AuthPolicies.Administrator);

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Library API v1"));
        }

        return app;
    }
}
