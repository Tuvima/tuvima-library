using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Api.Endpoints;

public static class PlayerEndpoints
{
    public static IEndpointRouteBuilder MapPlayerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/player")
            .WithTags("Player")
            .AddEndpointFilter(new PlayerResourceFailureFilter());

        MapAdaptationEndpoints(group);

        group.MapPost("/story-moments/{assetId:guid}", async (Guid assetId, StoryMomentRequest request, HttpResponse response,
            PlayerCatalogueScope scope, [Microsoft.AspNetCore.Mvc.FromServices] StoryMomentReader reader, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(request.ProfileId, ct);
            await scope.RequireAssetAsync(assetId, ct, request.WorkId);
            if (!double.IsFinite(request.PositionSeconds) || request.PositionSeconds is < 0 or > 2147483647 ||
                request.Search?.Length > 80)
            {
                return ApiErrors.BadRequest("Choose a valid position and a short search term.");
            }
            response.Headers.CacheControl = "private, no-store";
            if (request.CompareVersions)
            {
                var services = response.HttpContext.RequestServices;
                var comparison = await reader.CompareAsync(assetId, request, await scope.AssetsAsync(ct),
                    await scope.IsServerAdministratorAsync(ct), services.GetRequiredService<ReadingSyncService>(),
                    services.GetRequiredService<AdaptationAlignmentService>(), services.GetRequiredService<IUserStateStore>(),
                    services.GetRequiredService<IUserPlaybackSettingsService>(), ct);
                return Results.Ok(new StoryMoments([], [], null, [], Comparison: comparison));
            }
            if (request.RevealKeptScene && (request.ProfileId == Guid.Empty || !await scope.IsServerAdministratorAsync(ct)))
            {
                return ApiErrors.NotFound("No accessible scene comparison.");
            }
            var result = await reader.ReadAsync(assetId, request, await scope.AssetsAsync(ct), ct);
            return result == null ? ApiErrors.NotFound("Story moments are unavailable for this selection.") : Results.Ok(result);
        })
        .WithName("ReadStoryMoments")
        .WithSummary("Find personal story bookmarks and verified passages through the selected position.")
        .Produces<StoryMoments>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPut("/story-moments", async (StoryBookmarkLink request, PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] AudiobookBookmarkRepository bookmarks, CancellationToken ct) =>
        {
            var profile = await scope.RequireProfileAsync(request.ProfileId, ct);
            var allowed = await scope.AssetsAsync(ct);
            async Task<Guid?> Asset(Guid id, string kind)
            {
                var mark = await bookmarks.GetByIdAsync(id, ct);
                return mark != null && mark.ProfileId == profile && !mark.IsGlobal &&
                    allowed.Any(r => r.AssetId == mark.AssetId && r.WorkId == mark.WorkId &&
                        MediaTypeClassifier.GetDisplayLabel(r.MediaType) == kind) ? mark.AssetId : null;
            }

            var scene = await Asset(request.Scene, "TV");
            var target = request.Narration ?? request.RemoveNarration;
            var audio = target is Guid id ? await Asset(id, "Audiobook") : null;
            if (scene == null || audio == null || (request.Narration != null && request.RemoveNarration != null))
            {
                return ApiErrors.NotFound("The story bookmark or connection is unavailable.");
            }
            return await bookmarks.LinkStoryAsync(profile, request.Scene, scene.Value, request.Narration, audio, ct, request.RemoveNarration)
                ? Results.NoContent() : ApiErrors.NotFound("The story bookmark or connection is unavailable.");
        })
        .WithName("LinkStoryBookmarks")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Link or unlink the active profile's episode bookmark and audiobook bookmark.")
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapPost("/reading-sync/{assetId:guid}/predict", async (
            Guid assetId, ReadingSyncHint hint, PlayerCatalogueScope scope, HttpResponse response,
            [Microsoft.AspNetCore.Mvc.FromServices] ReadingSyncService sync,
            [Microsoft.AspNetCore.Mvc.FromServices] MediaEngine.Storage.WorkSignal signals,
            [Microsoft.AspNetCore.Mvc.FromServices] IConfigurationLoader configuration, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(hint.ProfileId, ct);
            if (!sync.AcceptingHints)
            {
                return Results.Ok(false);
            }
            await scope.RequireAssetAsync(assetId, ct);
            var inWindow = ReadingSyncSchedule.InWindow(configuration.LoadTranscoding().MaintenanceWindow,
                TimeOnly.FromDateTime(DateTime.Now));
            var visible = await scope.AssetIdsAsync(ct);
            var prepared = await sync.PredictAsync(assetId, hint, visible, inWindow, signals, ct);
            if (hint.PositionMs.HasValue)
            {
                response.Headers[ReadingSyncHint.LeadHeader] = sync.PredictionLeadMs.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return Results.Ok(prepared);
        })
        .WithName("PredictReadingSyncPosition")
        .WithSummary("Prepare a local match for a settled page or playing file without changing progress.")
        .Produces<bool>()
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapGet("/reading-sync/{assetId:guid}/target", async (
            Guid assetId, long? positionMs, PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] ReadingSyncService sync, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(null, ct);
            await scope.RequireAssetAsync(assetId, ct);
            var visible = (await scope.AssetsAsync(ct)).Select(row => row.AssetId).ToHashSet();
            var target = sync.Target(assetId, visible, positionMs) ?? new ReadingSyncTargetDto(null, false);
            return Results.Ok(positionMs == null ? target with { ChapterLabels = sync.ChapterLabels(assetId, visible) } : target);
        })
        .WithName("GetReadingSyncTarget")
        .WithSummary("Check whether a paired book is available and a requested passage is still pending.")
        .Produces<ReadingSyncTargetDto>()
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapGet("/reading-sync/{assetId:guid}", async (
            Guid assetId, PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] ReadingSyncService sync, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(null, ct);
            await scope.RequireAssetAsync(assetId, ct);
            var visible = (await scope.AssetsAsync(ct)).GroupBy(row => row.AssetId)
                .ToDictionary(group => group.Key, group => group.First().RootWorkId);
            return Results.Ok(sync.Matches(assetId, visible).ToArray());
        })
        .WithName("GetReadingSyncMatches")
        .WithSummary("Find cached passages across accessible counterpart files without starting speech work.")
        .Produces<ReadingSyncMatchDto[]>()
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapGet("/reading-sync/{bookId:guid}/{audioId:guid}", async (
            Guid bookId, Guid audioId, PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] ReadingSyncService sync, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(null, ct);
            await scope.RequireAssetAsync(bookId, ct);
            await scope.RequireAssetAsync(audioId, ct);
            return Results.Ok(sync.Read(bookId, audioId));
        })
        .WithName("GetReadingSyncAnchors")
        .WithSummary("Read verified EPUB word and audio time spans for two accessible assets.")
        .Produces<ReadingSyncAnchorDto[]>()
        .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPost("/reading-sync/{bookId:guid}/{audioId:guid}", async (
            Guid bookId, Guid audioId, long positionMs, PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] ReadingSyncService sync, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(null, ct);
            await scope.RequireAssetAsync(bookId, ct);
            await scope.RequireAssetAsync(audioId, ct);
            if (positionMs < 0)
            {
                return ApiErrors.BadRequest("The listening position cannot be negative.");
            }

            var hits = sync.Read(bookId, audioId).Where(x => x.StartMs <= positionMs && positionMs < x.EndMs).ToArray();
            if (!hits.Any(hit => hit.IsSentence) && await sync.RequestAsync(bookId, audioId, positionMs, ct))
            {
                return Results.Accepted();
            }
            return hits.Length > 0 ? Results.Ok(hits) : Results.NoContent();
        })
        .WithName("CheckReadingSyncPosition")
        .WithSummary("Check a file-relative listening position or queue a permitted local check without moving progress.")
        .Produces<ReadingSyncAnchorDto[]>()
        .Produces(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapGet("/capabilities", (PlayerService player) =>
            Results.Ok(player.GetCapabilities()))
        .WithName("GetPlayerCapabilities")
        .WithSummary("Return capabilities for Engine-backed player clients.")
        .Produces<PlayerCapabilitiesDto>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapGet("/state", async (
            Guid? profileId,
            string? deviceId,
            string? client,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            var identity = Bind(user, profileId, deviceId, client);
            var state = await player.GetStateAsync(identity.ProfileId, identity.DeviceId, identity.Client, ct);
            return Results.Ok(state);
        })
        .WithName("GetPlayerState")
        .WithSummary("Return the current player session state and queue.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.QueueRead);

        group.MapPost("/queue/replace", async (
            PlayerQueueMutationDto request,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await player.ReplaceQueueAsync(Bind(user, request), ct));
            }
            catch (PlayerStateConflictException ex)
            {
                return ApiErrors.Conflict(ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("ReplacePlayerQueue")
        .WithSummary("Replace the queue and start playback from the requested item.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireClientScope(ClientApiScopes.QueueWrite);

        group.MapPost("/queue/items", async (
            PlayerQueueMutationDto request,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            try
            {
                var insertNext = string.Equals(request.Mode, PlayerQueueMutationModes.AddNext, StringComparison.OrdinalIgnoreCase);
                return Results.Ok(await player.AddQueueItemsAsync(Bind(user, request), insertNext, ct));
            }
            catch (PlayerStateConflictException ex)
            {
                return ApiErrors.Conflict(ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("AddPlayerQueueItems")
        .WithSummary("Add works to the current queue at the end or next slot.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireClientScope(ClientApiScopes.QueueWrite);

        group.MapMethods("/queue/order", ["PUT", "POST"], async (
            PlayerQueueMutationDto request,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await player.ReorderQueueAsync(Bind(user, request), ct));
            }
            catch (PlayerStateConflictException ex)
            {
                return ApiErrors.Conflict(ex.Message);
            }
        })
        .WithName("ReorderPlayerQueue")
        .WithSummary("Persist a new queue order.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireClientScope(ClientApiScopes.QueueWrite);

        group.MapDelete("/queue/items/{queueItemId:guid}", async (
            Guid queueItemId,
            Guid? profileId,
            string? deviceId,
            string? client,
            long? expectedStateVersion,
            bool? force,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            try
            {
                var request = new PlayerQueueMutationDto
                {
                    ProfileId = profileId,
                    DeviceId = deviceId,
                    Client = client,
                    ExpectedStateVersion = expectedStateVersion,
                    Force = force.GetValueOrDefault(),
                };
                return Results.Ok(await player.RemoveQueueItemAsync(queueItemId, Bind(user, request), ct));
            }
            catch (PlayerStateConflictException ex)
            {
                return ApiErrors.Conflict(ex.Message);
            }
        })
        .WithName("RemovePlayerQueueItem")
        .WithSummary("Remove one queue item.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireClientScope(ClientApiScopes.QueueWrite);

        group.MapPost("/command", async (
            PlayerCommandRequestDto request,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            try
            {
                var state = await player.ApplyCommandAsync(Bind(user, request), ct);
                return Results.Ok(state);
            }
            catch (ArgumentException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("SendPlayerCommand")
        .WithSummary("Send a playback command such as play, pause, next, seek, volume, speed, shuffle, or repeat.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost("/heartbeat", async (
            PlayerHeartbeatDto request,
            ClaimsPrincipal user,
            HttpContext http,
            IRequestAuthorityResolver authorities,
            PlayerService player,
            CancellationToken ct) =>
        {
            if (request.PlaybackRate is double rate && !PlaybackRatePolicy.IsValid(rate))
            {
                return ApiErrors.BadRequest($"Playback speed must be finite and between {PlaybackRatePolicy.Minimum} and {PlaybackRatePolicy.Maximum}.");
            }

            if (!HasValidTelemetryNumbers(request))
            {
                return ApiErrors.BadRequest("Playback heartbeat numeric values must be finite and non-negative.");
            }

            try
            {
                // The offline replay fields count only for a paired app's own token.
                var authority = await authorities.ResolveAsync(http, ct);
                var state = await player.HeartbeatAsync(OfflineProgressSyncPolicy.ForCaller(Bind(user, request), authority), ct);
                return Results.Ok(state);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("PostPlayerHeartbeat")
        .WithSummary("Update active player timing and persist exact resume progress.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapPost("/session/takeover", async (
            PlayerSessionTakeoverRequestDto request,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await player.TakeoverAsync(Bind(user, request), ct));
            }
            catch (PlayerSessionConflictException ex)
            {
                return ApiErrors.Conflict(ex.Message);
            }
        })
        .WithName("TakeOverPlayerSession")
        .WithSummary("Take control of a stale or explicitly forced player session from another client.")
        .Produces<PlayerStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapGet("/audiobooks/{workId:guid}/history", async (
            Guid workId,
            Guid? profileId,
            int? limit,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            // A caller-supplied limit is clamped to PagedRequest.MaxLimit; when absent, null is
            // preserved so the service falls back to the profile's configured history limit.
            var clampedLimit = limit.HasValue ? PagedRequest.From(null, limit).Limit : (int?)null;
            var identity = Bind(user, profileId, null, null);
            var history = await player.GetAudiobookHistoryAsync(identity.ProfileId, workId, clampedLimit, ct);
            return Results.Ok(history);
        })
        .WithName("GetAudiobookListenHistory")
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.ProgressRead, "work", "workId")
        .WithSummary("Return recent qualified audiobook listen checkpoints for resume recovery.")
        .Produces<IReadOnlyList<AudiobookListenHistoryItemDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapGet("/audiobooks/{workId:guid}/bookmarks", async (
            Guid workId,
            Guid? profileId,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            var identity = Bind(user, profileId, null, null);
            var bookmarks = await player.GetAudiobookBookmarksAsync(identity.ProfileId, workId, ct);
            return Results.Ok(bookmarks);
        })
        .WithName("GetAudiobookBookmarks")
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.ProgressRead, "work", "workId")
        .WithSummary("Return the profile's own bookmarks for a work plus the title's Everyone list (the administrator's set, else every profile's pooled), each marked with IsYours and InEveryone. Works for videos and audiobooks.")
        .Produces<IReadOnlyList<AudiobookBookmarkDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPost("/audiobooks/{workId:guid}/bookmarks", async (
            Guid workId,
            Guid? profileId,
            CreateAudiobookBookmarkRequestDto request,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            if (!PlayerService.TryNormalizeAudiobookBookmarkRequest(request, out var normalizedRequest, out var validationError))
            {
                return ApiErrors.BadRequest(validationError!);
            }

            var identity = Bind(user, profileId, null, null);
            var bookmark = await player.CreateAudiobookBookmarkAsync(identity.ProfileId, workId, normalizedRequest!, ct);
            return Results.Created($"/player/audiobooks/{workId:D}/bookmarks/{bookmark.Id:D}", bookmark);
        })
        .WithName("CreateAudiobookBookmark")
        .WithSummary("Save the current playback position of a video or audiobook as the profile's own bookmark. Global bookmarks are made in the editor, so isGlobal is refused.")
        .Produces<AudiobookBookmarkDto>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapPut("/audiobooks/bookmarks/{bookmarkId:guid}", async (
            Guid bookmarkId,
            Guid? profileId,
            UpdateAudiobookBookmarkRequestDto request,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            if (!PlayerService.TryNormalizeAudiobookBookmarkUpdate(request, out var normalizedRequest, out var validationError))
            {
                return ApiErrors.BadRequest(validationError!);
            }

            var identity = Bind(user, profileId, null, null);
            var updated = await player.UpdateOwnAudiobookBookmarkAsync(identity.ProfileId, bookmarkId, normalizedRequest!, ct);
            return updated is null ? ApiErrors.NotFound($"Bookmark '{bookmarkId}' not found.") : Results.Ok(updated);
        })
        .WithName("UpdateAudiobookBookmark")
        .WithSummary("Rename one of the caller's own bookmarks and change its note. Anyone else's bookmark, and one in the administrator's set, is not found.")
        .Produces<AudiobookBookmarkDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapDelete("/audiobooks/bookmarks/{bookmarkId:guid}", async (
            Guid bookmarkId,
            Guid? profileId,
            ClaimsPrincipal user,
            PlayerService player,
            CancellationToken ct) =>
        {
            var identity = Bind(user, profileId, null, null);
            var deleted = await player.DeleteAudiobookBookmarkAsync(identity.ProfileId, bookmarkId, ct);
            return deleted ? Results.NoContent() : ApiErrors.NotFound($"Bookmark '{bookmarkId}' not found.");
        })
        .WithName("DeleteAudiobookBookmark")
        .WithSummary("Delete one of the caller's own bookmarks. A bookmark in the administrator's set is removed in the editor, never here.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapGet("/audiobooks/{workId:guid}/chapter-overrides", async (
            Guid workId,
            Guid? assetId,
            AudiobookChapterNamingService naming,
            PlayerCatalogueScope scope,
            CancellationToken ct) =>
        {
            if (assetId.HasValue)
            {
                await scope.RequireAssetAsync(assetId.Value, ct, workId);
            }

            var allowed = await scope.AssetIdsAsync(ct);
            var overrides = await naming.GetOverridesAsync(workId, assetId, ct);
            return Results.Ok(overrides.Where(item => allowed.Contains(item.AssetId)).ToList());
        })
        .WithName("GetAudiobookChapterTitleOverrides")
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "work", "workId")
        .WithSummary("Return display-only audiobook chapter title overrides.")
        .Produces<IReadOnlyList<AudiobookChapterTitleOverrideDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPost("/audiobooks/{workId:guid}/chapter-overrides", async (
            Guid workId,
            UpsertAudiobookChapterTitleOverrideRequestDto request,
            AudiobookChapterNamingService naming,
            CancellationToken ct) =>
        {
            try
            {
                var saved = await naming.UpsertOverrideAsync(workId, request, ct);
                return Results.Ok(saved);
            }
            catch (ArgumentException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
            catch (KeyNotFoundException ex)
            {
                return ApiErrors.NotFound(ex.Message);
            }
        })
        .WithName("UpsertAudiobookChapterTitleOverride")
        .WithSummary("Create or update one display-only audiobook chapter title override.")
        .Produces<AudiobookChapterTitleOverrideDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite);

        group.MapDelete("/audiobooks/{workId:guid}/chapter-overrides/{assetId:guid}/{chapterIndex:int}", async (
            Guid workId,
            Guid assetId,
            int chapterIndex,
            AudiobookChapterNamingService naming,
            CancellationToken ct) =>
        {
            var deleted = await naming.DeleteOverrideAsync(workId, assetId, chapterIndex, ct);
            return deleted
                ? Results.NoContent()
                : ApiErrors.NotFound($"Chapter title override not found for work '{workId}', asset '{assetId}', chapter {chapterIndex}.");
        })
        .WithName("DeleteAudiobookChapterTitleOverride")
        .WithSummary("Delete one display-only audiobook chapter title override.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite);

        return app;
    }

    internal static (Guid? ProfileId, string? DeviceId, string? Client) Bind(
        ClaimsPrincipal user, Guid? profileId, string? deviceId, string? client)
    {
        var trustedProfile = Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var parsedProfile)
            ? parsedProfile
            : profileId;
        var trustedDevice = user.FindFirstValue(TuvimaClaimTypes.DeviceId) ?? deviceId;
        var trustedClient = user.FindFirstValue(TuvimaClaimTypes.ClientId) ?? client;
        return (trustedProfile, trustedDevice, trustedClient);
    }

    private static PlayerQueueMutationDto Bind(ClaimsPrincipal user, PlayerQueueMutationDto request)
    {
        var identity = Bind(user, request.ProfileId, request.DeviceId, request.Client);
        return request with { ProfileId = identity.ProfileId, DeviceId = identity.DeviceId, Client = identity.Client };
    }

    private static PlayerCommandRequestDto Bind(ClaimsPrincipal user, PlayerCommandRequestDto request)
    {
        var identity = Bind(user, request.ProfileId, request.DeviceId, request.Client);
        return request with { ProfileId = identity.ProfileId, DeviceId = identity.DeviceId, Client = identity.Client };
    }

    private static PlayerHeartbeatDto Bind(ClaimsPrincipal user, PlayerHeartbeatDto request)
    {
        var identity = Bind(user, request.ProfileId, request.DeviceId, request.Client);
        return request with { ProfileId = identity.ProfileId, DeviceId = identity.DeviceId, Client = identity.Client };
    }

    private static bool HasValidTelemetryNumbers(PlayerHeartbeatDto request) =>
        double.IsFinite(request.PositionSeconds) && request.PositionSeconds >= 0 &&
        (!request.DurationSeconds.HasValue ||
            double.IsFinite(request.DurationSeconds.Value) && request.DurationSeconds.Value >= 0) &&
        (!request.ProgressPct.HasValue ||
            double.IsFinite(request.ProgressPct.Value) && request.ProgressPct.Value >= 0) &&
        (!request.Volume.HasValue || double.IsFinite(request.Volume.Value)) &&
        (!request.PlaybackRate.HasValue || PlaybackRatePolicy.IsValid(request.PlaybackRate.Value)) &&
        request.Sequence is not < 0;

    private static PlayerSessionTakeoverRequestDto Bind(ClaimsPrincipal user, PlayerSessionTakeoverRequestDto request)
    {
        var identity = Bind(user, request.ProfileId, request.DeviceId, request.Client);
        return request with { ProfileId = identity.ProfileId, DeviceId = identity.DeviceId, Client = identity.Client };
    }

    internal static void MapAdaptationEndpoints(RouteGroupBuilder group)
    {
        async Task<bool> CanCompareAsync(PlayerCatalogueScope scope, Guid profile, Guid screen, Guid book, CancellationToken ct)
        {
            await scope.RequireProfileAsync(profile, ct);
            if (profile == Guid.Empty || screen == book || !await scope.IsServerAdministratorAsync(ct))
            {
                return false;
            }
            var rows = await scope.AssetsAsync(ct);
            return rows.Any(r => r.AssetId == screen && MediaTypeClassifier.Classify(r.MediaType) is MediaEngine.Domain.Enums.MediaType.Movies or MediaEngine.Domain.Enums.MediaType.TV)
                && rows.Any(r => r.AssetId == book && MediaTypeClassifier.Classify(r.MediaType) == MediaEngine.Domain.Enums.MediaType.Books);
        }

        group.MapPost("/adaptations/{assetId:guid}/books", async (Guid assetId, AdaptationSearch request,
            [Microsoft.AspNetCore.Mvc.FromServices] PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] AdaptationRepository store, CancellationToken ct) =>
        {
            await scope.RequireProfileAsync(request.ProfileId, ct);
            var rows = await scope.AssetsAsync(ct);
            if (!await scope.IsServerAdministratorAsync(ct) || !rows.Any(r => r.AssetId == assetId &&
                MediaTypeClassifier.Classify(r.MediaType) is MediaEngine.Domain.Enums.MediaType.Movies or MediaEngine.Domain.Enums.MediaType.TV))
            {
                return ApiErrors.NotFound("No accessible screen edition.");
            }
            var query = request.Query?.Trim();
            if (query is not { Length: >= 2 and <= 100 })
            {
                return Results.Ok(Array.Empty<AdaptationBook>());
            }
            var authorized = rows.Where(r =>
                MediaTypeClassifier.Classify(r.MediaType) == MediaEngine.Domain.Enums.MediaType.Books);
            return Results.Ok(store.FindBooks(authorized.Select(r => r.AssetId), query, ct));
        })
        .WithName("FindAdaptationBooks")
        .WithSummary("Find authorized EPUB editions for an adaptation review.")
        .Produces<AdaptationBook[]>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPost("/adaptations/{assetId:guid}/clip", async (Guid assetId, PassageRequest request,
            [Microsoft.AspNetCore.Mvc.FromServices] PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] AdaptationAlignmentService alignment,
            [Microsoft.AspNetCore.Mvc.FromServices] IFFmpegService ffmpeg, HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "private, no-store";
            if (request.Pair == null || !await CanCompareAsync(scope, request.Pair.ProfileId, assetId, request.Pair.BookAssetId, ct))
            {
                return ApiErrors.NotFound("No accessible adaptation pair.");
            }

            var clip = await alignment.ClipAsync(assetId, request, ffmpeg, ct);
            return clip == null ? ApiErrors.NotFound("No scene preview available.") : Results.Bytes(clip, "video/mp4");
        })
        .WithName("PreviewAdaptationScene")
        .WithSummary("Play a short private excerpt at a saved comparison cue without changing progress.")
        .Produces(StatusCodes.Status200OK, contentType: "video/mp4")
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPost("/adaptations/{assetId:guid}/passage", async (Guid assetId, PassageRequest request,
            [Microsoft.AspNetCore.Mvc.FromServices] PlayerCatalogueScope scope,
            [Microsoft.AspNetCore.Mvc.FromServices] AdaptationAlignmentService alignment, HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "private, no-store";
            if (request.Pair == null || !await CanCompareAsync(scope, request.Pair.ProfileId, assetId, request.Pair.BookAssetId, ct))
            {
                return ApiErrors.NotFound("No accessible adaptation pair.");
            }
            var result = await alignment.PreviewAsync(assetId, request, ct);
            return result == null ? ApiErrors.NotFound("No matching passage.") : Results.Ok(result);
        })
        .WithName("PreviewAdaptationPassage")
        .WithSummary("Read an excerpt for one private comparison without storing the text.")
        .Produces<PassagePreview>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPost("/adaptations/{assetId:guid}", async (Guid assetId, AdaptationRequest request,
            [Microsoft.AspNetCore.Mvc.FromServices] PlayerCatalogueScope scope, [Microsoft.AspNetCore.Mvc.FromServices] AdaptationAlignmentService alignment, CancellationToken ct) =>
        {
            if (!await CanCompareAsync(scope, request.ProfileId, assetId, request.BookAssetId, ct))
            {
                return ApiErrors.NotFound("No accessible adaptation pair.");
            }
            try
            {
                var result = await alignment.MatchAsync(assetId, request, ct);
                if (result == null)
                {
                    return ApiErrors.NotFound("No usable edition or indexed track.");
                }

                return Results.Ok(alignment.Assess(result, await scope.AssetIdsAsync(ct), ct, request.UseLocalAi));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException ||
                ex.GetType().Namespace?.StartsWith("VersOne.Epub", StringComparison.Ordinal) == true)
            {
                return ApiErrors.Conflict("Alignment unavailable. Check the files, speech settings and maintenance schedule.");
            }
        })
        .WithName("CompareAdaptation")
        .WithSummary("Compare an authorized screen edition with a selected EPUB for private administrator review.")
        .Produces<AdaptationResult>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPut("/adaptations/{assetId:guid}/review", async (Guid assetId, AdaptationReview request,
            [Microsoft.AspNetCore.Mvc.FromServices] AdaptationAlignmentService alignment,
            [Microsoft.AspNetCore.Mvc.FromServices] PlayerCatalogueScope scope, [Microsoft.AspNetCore.Mvc.FromServices] AdaptationRepository store, CancellationToken ct) =>
        {
            if (!await CanCompareAsync(scope, request.ProfileId, assetId, request.BookAssetId, ct))
            {
                return ApiErrors.NotFound("No accessible adaptation pair.");
            }
            if (request.Replacement != null)
            {
                var pair = new AdaptationRequest(request.ProfileId, request.BookAssetId, request.SubtitleTrackId, request.UseSpeech, request.UseLocalAi);
                var check = new PassageRequest(pair, request.Revision, request.Index, request.Replacement);
                if (await alignment.PreviewAsync(assetId, check, ct) == null)
                {
                    return ApiErrors.Conflict("The selected passage has changed.");
                }
            }
            return await store.ReviewAsync(assetId, request, ct)
                ? Results.NoContent() : ApiErrors.Conflict("Review is stale or invalid. Reload the comparison.");
        })
        .WithName("ReviewAdaptation")
        .WithSummary("Keep, classify or reject a candidate on this profile. Does not publish or seek.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead, deniedAsNotFound: true)
        .RequireClientScope(ClientApiScopes.ProgressWrite);
    }
}
