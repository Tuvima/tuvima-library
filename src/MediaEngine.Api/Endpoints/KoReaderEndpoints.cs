using System.Text.Json;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Progress;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

internal static class KoReaderEndpoints
{
    internal static void MapKoReaderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/read/kosync").WithTags("Reader")
            .WithMetadata(new KoSyncEndpoint()).RequireRateLimiting("reader_files");

        group.MapGet("/plugin/version", ReadestExchange.Version)
            .Produces<ReadestExchange.VersionResponse>()
            .RequireProfileOperation(ApplicationPermissionIds.ProgressRead);

        group.MapPost("/plugin/match-check", ReadestExchange.MatchAsync)
            .Produces<ReadestExchange.MatchResponse>()
            .RequireProfileOperation(ApplicationPermissionIds.ProgressRead);

        group.MapPost("/plugin/annotations/exchange", ReadestExchange.ExchangeAsync)
            .Produces<ReadestExchange.Exchange>()
            .RequireProfileOperation(ApplicationPermissionIds.ProgressWrite);

        group.MapPost("/plugin/annotations/exchange-ack", ReadestExchange.AckAsync)
            .Produces<ReadestExchange.Acknowledgement>()
            .RequireProfileOperation(ApplicationPermissionIds.ProgressWrite);

        group.MapGet("/users/auth", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return context.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "kosync")
                ? Results.Ok(new ReaderAuthorization("OK")) : Results.Unauthorized();
        }).Produces<ReaderAuthorization>().RequireProfileOperation(ApplicationPermissionIds.ProgressRead);

        group.MapGet("/syncs/progress/{document}", (string document, HttpContext context, CancellationToken ct) =>
            KoReaderHttpHandler.SyncAsync(context, document, null, ct))
            .Produces<ReaderPosition>().RequireProfileOperation(ApplicationPermissionIds.ProgressRead);

        group.MapPut("/syncs/progress", async (HttpContext context, CancellationToken ct) =>
        {
            if (context.Request.ContentLength is null or <= 0 or > 16384 || !context.Request.HasJsonContentType())
            {
                return ApiErrors.BadRequest("Invalid reader progress.");
            }
            try
            {
                var push = await context.Request.ReadFromJsonAsync<ReaderPush>(cancellationToken: ct);
                if (push?.Document is null || push.Progress is not { Length: > 0 and <= 2048 } ||
                    push.Percentage is not (>= 0 and <= 1))
                {
                    return ApiErrors.BadRequest("Invalid reader progress.");
                }
                return await KoReaderHttpHandler.SyncAsync(context, push.Document, push, ct);
            }
            catch (JsonException)
            {
                return ApiErrors.BadRequest("Invalid reader progress.");
            }
        }).Produces<ReaderReceipt>().RequireProfileOperation(ApplicationPermissionIds.ProgressWrite);
    }
}
