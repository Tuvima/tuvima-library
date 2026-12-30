using System.Globalization;
using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Details;
using MediaEngine.Application.Playback;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Progress;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Api.Endpoints;

public static class ProgressEndpoints
{
    public static IEndpointRouteBuilder MapProgressEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/progress")
                       .WithTags("Progress")
                       .AddEndpointFilter(new PlayerResourceFailureFilter())
                       .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/{assetId:guid}", async (
            Guid assetId,
            ClaimsPrincipal user,
            IUserStateStore stateStore,
            CancellationToken ct) =>
        {
            var uid = ResolveUserId(user);
            var state = await stateStore.GetAsync(uid, assetId, ct);
            return state is null
                ? ApiErrors.NotFound("No progress recorded for this asset.")
                : Results.Ok(MapStateResponse(state));
        })
        .Produces<UserStateResponse>(StatusCodes.Status200OK)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressRead)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapGet("/{assetId:guid}/narration", async (
            Guid assetId, PlayerCatalogueScope scope, IUserStateStore states,
            [Microsoft.AspNetCore.Mvc.FromServices] MediaEngine.Storage.Playback.ReadingSyncRepository pairs,
            CancellationToken ct) =>
        {
            var profile = await scope.RequireProfileAsync(null, ct);
            if (pairs.LatestNarration(profile, assetId) is not Guid audio)
            {
                return Results.NoContent();
            }
            await scope.RequireAssetAsync(audio, ct);
            var state = await states.GetAsync(profile, audio, ct);
            return state is null ? Results.NoContent() : Results.Ok(MapStateResponse(state));
        })
        .Produces<UserStateResponse>()
        .Produces(StatusCodes.Status204NoContent)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressRead)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPut("/{assetId:guid}", async (
            Guid assetId,
            ProgressUpdateRequest body,
            ClaimsPrincipal user,
            HttpContext http,
            IRequestAuthorityResolver authorities,
            IUserStateStore stateStore,
            IMediaAssetRepository assetRepo,
            CancellationToken ct) =>
        {
            var authority = await authorities.ResolveAsync(http, ct);
            return await PutProgressAsync(
                assetId, body, ResolveUserId(user), DateTimeOffset.UtcNow,
                OfflineProgressSyncPolicy.MayReplayOffline(authority), authority.DeviceId, stateStore, assetRepo, ct);
        })
        .Produces<UserStateResponse>(StatusCodes.Status200OK)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressWrite)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapGet("/journey", async (
            ClaimsPrincipal user,
            string? collectionId,
            int? limit,
            JourneyReadService journeyReadService,
            PlayerCatalogueScope scope,
            CancellationToken ct) =>
        {
            var uid = await scope.RequireProfileAsync(ResolveUserId(user), ct);
            var parsedCollectionId = Guid.TryParse(collectionId, out var value) ? value : (Guid?)null;
            var page = PagedRequest.From(null, limit, defaultLimit: 5);
            IReadOnlyList<JourneyItemResponse> results =
                await journeyReadService.GetAuthorizedJourneyAsync(uid, parsedCollectionId, await scope.AssetIdsAsync(ct), page.Limit, ct);
            return Results.Ok(results.Select(MapJourneyItem).ToList());
        })
        .Produces<IReadOnlyList<JourneyItemDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapGet("/status/{entityType}/{targetId:guid}", async (
            MediaEngine.Contracts.Details.DetailEntityType entityType, Guid targetId, ClaimsPrincipal user,
            IPersonalStatusRepository repository, PlayerCatalogueScope scope, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(ResolveUserId(user), ct);
            var status = await repository.ReadAsync(ResolveUserId(user), new PersonalStatusTarget(targetId,
                PersonalStatusPolicy.MediaTypeFor(entityType))
            { AuthorizedAssetIds = await scope.AssetIdsAsync(ct) }, ct);
            return Results.Ok(new PersonalStatusInfo(status.Revision, status.OwnedCount, status.StartedCount, status.CompletedCount, status.Hidden));
        }).Produces<PersonalStatusInfo>(StatusCodes.Status200OK)
          .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPost("/status", async (PersonalStatusRequest body, ClaimsPrincipal user,
            IPersonalStatusRepository repository, PlayerCatalogueScope scope, CancellationToken ct) =>
        {
            try
            {
                await scope.RequireProfileAsync(ResolveUserId(user), ct);
                var result = await repository.ExecuteAsync(ResolveUserId(user),
                    new PersonalStatusTarget(body.TargetId, PersonalStatusPolicy.MediaTypeFor(body.EntityType)) { AuthorizedAssetIds = await scope.AssetIdsAsync(ct) },
                    (PersonalStatusCommand)body.Action, body.CommandId, body.ExpectedRevision, ct);
                return Results.Ok(new PersonalStatusCommandResult(result.CommandId, result.AffectedCount, result.Revision));
            }
            catch (StateRevisionConflictException ex) { return ApiErrors.Conflict(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.BadRequest(ex.Message); }
        }).Produces<PersonalStatusCommandResult>(StatusCodes.Status200OK)
          .RequireClientScope(ClientApiScopes.ProgressWrite);
        group.MapPost("/status/{commandId:guid}/undo", async (Guid commandId, ClaimsPrincipal user,
            IPersonalStatusRepository repository, PlayerCatalogueScope scope, CancellationToken ct) =>
        {
            try
            {
                await scope.RequireProfileAsync(ResolveUserId(user), ct);
                var result = await repository.UndoAsync(ResolveUserId(user), commandId, ct, await scope.AssetIdsAsync(ct));
                return Results.Ok(new PersonalStatusCommandResult(result.CommandId, result.AffectedCount, result.Revision));
            }
            catch (StateRevisionConflictException ex) { return ApiErrors.Conflict(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.BadRequest(ex.Message); }
        }).Produces<PersonalStatusCommandResult>(StatusCodes.Status200OK)
          .RequireClientScope(ClientApiScopes.ProgressWrite);
        group.MapGet("/status/{entityType}/{targetId:guid}/history", async (
            MediaEngine.Contracts.Details.DetailEntityType entityType, Guid targetId, ClaimsPrincipal user,
            IPersonalStatusRepository repository, PlayerCatalogueScope scope, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(ResolveUserId(user), ct);
            var items = await repository.HistoryAsync(ResolveUserId(user), new PersonalStatusTarget(targetId,
                PersonalStatusPolicy.MediaTypeFor(entityType))
            { AuthorizedAssetIds = await scope.AssetIdsAsync(ct) }, ct);
            return Results.Ok(items.Select(r => new PersonalStatusHistoryItem(r.Id, r.Command, r.ChangedAt, r.Undone)));
        }).Produces<IReadOnlyList<PersonalStatusHistoryItem>>(StatusCodes.Status200OK)
          .RequireClientScope(ClientApiScopes.ProgressRead);

        var choices = app.MapGroup("/api/v1/progress")
            .WithTags("Progress")
            .AddEndpointFilter(new PlayerResourceFailureFilter())
            .RequireAuthorization(AuthPolicies.DashboardInteractive);

        choices.MapGet("/conflicts", async (
            HttpContext http, PlayerCatalogueScope scope, IUserStateStore states, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var profile = await scope.RequireProfileAsync(null, ct);
            var pending = await states.GetPendingAsync(profile, ct);
            var results = new List<ProgressConflict>();
            foreach (var item in pending)
            {
                var assetId = item.Candidate.AssetId;
                var asset = (await scope.AssetsAsync(ct)).FirstOrDefault(a => a.AssetId == assetId);
                if (asset is null)
                {
                    continue;
                }

                var display = await scope.DisplayContextAsync(asset, ct);
                results.Add(new ProgressConflict(item.Id, assetId, display.Title, item.Current?.Revision ?? 0,
                    item.DeviceName, item.Current is null ? null : Point(item.Current), Point(item.Candidate), item.SameVersion,
                    item.CurrentDeviceName));
            }

            return Results.Ok(results);
        }).Produces<IReadOnlyList<ProgressConflict>>();

        choices.MapPost("/{assetId:guid}/conflicts/{id:guid}", async (
            Guid assetId, Guid id, ProgressChoice body, PlayerCatalogueScope scope, IUserStateStore states, CancellationToken ct) =>
        {
            if (body.UseDevice is not { } useDevice || body.ExpectedRevision is not { } revision || revision < 0)
            {
                return ApiErrors.BadRequest("Select a position and supply the displayed revision.");
            }
            var profile = await scope.RequireProfileAsync(null, ct);
            await scope.RequireAssetAsync(assetId, ct);
            return await states.ResolveAsync(profile, assetId, id, revision, useDevice, ct)
                ? Results.NoContent()
                : ApiErrors.Conflict("The saved position or version changed. Review the latest positions.");
        }).Produces(StatusCodes.Status204NoContent)
          .RequireCatalogueAssetAccess(ApplicationPermissionIds.ProgressWrite);

        return app;
    }

    internal static ProgressPoint Point(UserState state)
    {
        var props = state.ExtendedProperties;
        var page = props.GetValueOrDefault("page") ?? props.GetValueOrDefault("last_page_read");
        var cfi = props.GetValueOrDefault("cfi");
        var chapter = ReaderLocation.TryParse(cfi)?.Chapter + 1;
        return new ProgressPoint(state.ProgressPct, state.LastAccessed,
            props.GetValueOrDefault("media_kind") != "reading" &&
            double.TryParse(props.GetValueOrDefault("position_seconds"), CultureInfo.InvariantCulture, out var seconds)
                && double.IsFinite(seconds) && seconds >= 0 ? seconds : null,
            int.TryParse(page, out var number) ? number : null, chapter, TextPosition(cfi));
    }

    // Keep path and offset for positions within one paragraph. CFI assertions
    // may include excerpts and must stay out of the review projection.
    private static string? TextPosition(string? cfi)
    {
        if (cfi is not { Length: <= 1024 } || !cfi.StartsWith("epubcfi(/", StringComparison.Ordinal) || !cfi.EndsWith(')'))
        {
            return null;
        }
        var path = new System.Text.StringBuilder();
        var assertion = false;
        foreach (var ch in cfi.AsSpan(8, cfi.Length - 9))
        {
            if (ch == '^')
            {
                return null;
            }

            if (assertion)
            {
                assertion = ch != ']';
                continue;
            }
            if (ch == '[')
            {
                assertion = true;
            }
            else if (char.IsAsciiDigit(ch) || ch is '/' or ':' or ',' or '!' or '.')
            {
                path.Append(ch);
            }
            else
            {
                return null;
            }
        }
        return assertion ? null : path.ToString();
    }

    internal static async Task<IResult> PutProgressAsync(
        Guid assetId,
        ProgressUpdateRequest body,
        Guid userId,
        DateTimeOffset now,
        bool pairedApp,
        Guid? deviceId,
        IUserStateStore stateStore,
        IMediaAssetRepository assetRepo,
        CancellationToken ct)
    {
        var asset = await assetRepo.FindByIdAsync(assetId, ct);
        if (asset is null)
        {
            return ApiErrors.NotFound($"Asset '{assetId}' not found.");
        }

        var recordedAt = OfflineProgressSyncPolicy.ResolveClientTimestamp(pairedApp && deviceId.HasValue && body.Offline, body.ClientTimestamp, now);
        var state = new UserState
        {
            Revision = body.ExpectedRevision ?? 0,
            UserId = userId,
            AssetId = assetId,
            ContentHash = asset.ContentHash,
            ProgressPct = Math.Clamp(body.ProgressPct, 0.0, 100.0),
            LastAccessed = recordedAt ?? now,
            ExtendedProperties = body.ExtendedProperties is null ? [] : new(body.ExtendedProperties),
            // An applied offline replay also lands in the profile's history at the device's time, once: the key is the
            // device plus the device's own second, so a retry or repeat of this request updates the same entry.
            HistorySessionKey = recordedAt is null || body.ClientTimestamp is not { } deviceTime
                ? null
                : OfflineProgressSyncPolicy.HistorySessionKey(deviceId?.ToString("N") ?? "app", deviceTime),
        };

        if (recordedAt.HasValue && deviceId is { } pairedDevice && body.ClientTimestamp is { } timestamp)
        {
            state.ContentHash = body.ExpectedContentHash ?? string.Empty;
            foreach (var key in new[] { "hide_continue", "blocked_player_session_id", "status_changed_at", "player_device_id" })
            {
                state.ExtendedProperties.Remove(key);
            }
            foreach (var key in new[] { "player_session_id", "reader_session_id" })
            {
                if (state.ExtendedProperties.TryGetValue(key, out var session))
                {
                    state.ExtendedProperties[key] = $"offline:{pairedDevice:N}:{key}:{session}";
                }
            }

            var replay = await stateStore.ReplayAsync(state, pairedDevice, timestamp, body.ExpectedRevision, ct: ct);
            return replay.Current is null
                ? ApiErrors.Conflict("This position needs review in Library.")
                : Results.Ok(MapStateResponse(replay.Current) with { ProgressConflictPending = replay.Pending });
        }

        try { await stateStore.SaveAsync(state, ct); }
        catch (StateRevisionConflictException ex) { return ApiErrors.Conflict(ex.Message); }
        return Results.Ok(MapStateResponse(state));
    }

    private static Guid ResolveUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var parsed)
            ? parsed
            : throw new UnauthorizedAccessException("The authenticated profile identity is missing.");

    private static UserStateResponse MapStateResponse(UserState s) => new(
        UserId: s.UserId,
        AssetId: s.AssetId,
        ContentHash: s.ContentHash,
        ProgressPct: s.ProgressPct,
        LastAccessed: s.LastAccessed.UtcDateTime,
        ExtendedProperties: s.ExtendedProperties)
    { Revision = s.Revision };

    private static JourneyItemDto MapJourneyItem(JourneyItemResponse source) => new(
        source.AssetId,
        source.WorkId,
        source.CollectionId,
        source.Title,
        source.Author,
        source.CoverUrl,
        source.BackgroundUrl,
        source.BannerUrl,
        source.LogoUrl,
        source.CoverWidthPx,
        source.CoverHeightPx,
        source.BackgroundWidthPx,
        source.BackgroundHeightPx,
        source.BannerWidthPx,
        source.BannerHeightPx,
        source.Narrator,
        source.Series,
        source.SeriesPosition,
        source.Description,
        source.MediaType,
        source.ProgressPct,
        source.LastAccessed,
        source.CollectionDisplayName,
        source.ExtendedProperties,
        source.HeroUrl);
}
