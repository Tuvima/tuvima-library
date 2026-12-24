using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Application.Music;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Music;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Models;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Similar songs, radio, CUE sheets and the optional internet radio (spec music-similar-songs-and-radio). Every action takes the profile from
/// the caller's own claim, never from the request, and only ever returns songs the caller may see. Everything is computed on this machine;
/// the one outside contact is the station search of internet radio, which an administrator has to switch on first.
/// </summary>
public static class MusicRadioEndpoints
{
    public static IEndpointRouteBuilder MapMusicRadioEndpoints(this IEndpointRouteBuilder app)
    {
        MapSimilarSongs(app);
        MapRadio(app);
        MapInternetRadio(app);
        return app;
    }

    private static void MapSimilarSongs(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/music").WithTags("Music").RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/songs/{workId:guid}/cue", async (
            Guid workId,
            [FromServices] CueSheetService sheets,
            [FromServices] IDisplayProjectionReadService display,
            CancellationToken ct) =>
        {
            var allowed = await display.LoadVisibleWorkIdsAsync(ct).ConfigureAwait(false);
            var sheet = await sheets.ReadAsync(workId, allowed, ct).ConfigureAwait(false);
            return sheet is null ? ApiErrors.NotFound("No track list was found.") : Results.Ok(new CueTracksResponse
            {
                WorkId = sheet.WorkId,
                AssetId = sheet.AssetId,
                AlbumTitle = sheet.AlbumTitle,
                Year = sheet.Year,
                Tracks = sheet.Tracks.Select(track => new CueTrackDto
                {
                    Number = track.Number,
                    Title = track.Title,
                    Artist = track.Artist,
                    StartSeconds = track.StartSeconds,
                    DurationSeconds = track.DurationSeconds,
                }).ToList(),
            });
        })
        .WithName("GetSongCueTracks")
        .WithSummary("Lists the track boundaries in a one-file album without exposing file paths.")
        .Produces<CueTracksResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/songs/{workId:guid}/similar", async (
            Guid workId,
            int? count,
            bool? comparisonSound,
            [FromServices] SimilarSongsService service,
            [FromServices] IDisplayProjectionReadService display,
            CancellationToken ct) =>
        {
            var allowed = await display.LoadVisibleWorkIdsAsync(ct).ConfigureAwait(false);
            var result = await service.GetAsync(workId, count, allowed, ct, comparisonSound).ConfigureAwait(false);
            return result is null ? ApiErrors.NotFound("That song was not found.") : Results.Ok(ToDto(result));
        })
        .WithName("GetSimilarSongs")
        .WithSummary("Returns songs from your own Library that fit the given song (up to 50, 20 by default), with why each fits. Computed on this machine.")
        .Produces<SimilarSongsResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/analysis", async (
            [FromServices] SongAnalysisService analysis,
            [FromServices] IDisplayProjectionReadService display,
            CancellationToken ct) =>
        {
            // Counted over the songs this caller may see, so a hidden library never shows in the numbers.
            var allowed = await display.LoadVisibleWorkIdsAsync(ct).ConfigureAwait(false);
            return Results.Ok(ToDto(await analysis.GetProgressAsync(allowed, ct).ConfigureAwait(false)));
        })
        .WithName("GetMusicAnalysisProgress")
        .WithSummary("Returns how many songs have been analysed for similar songs and radio, out of how many.")
        .Produces<MusicAnalysisProgressDto>()
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPost("/analysis/rebuild", async ([FromServices] SongAnalysisService analysis, CancellationToken ct) =>
        {
            await analysis.RebuildAsync(ct).ConfigureAwait(false);
            return Results.NoContent();
        })
        .WithName("RebuildMusicAnalysis")
        .WithSummary("Forgets every song fingerprint so the background job makes them all again.")
        .Produces(StatusCodes.Status204NoContent)
        .RequireEffectiveAdministrator();
    }

    private static void MapRadio(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/music/radio").WithTags("Music radio").RequireAuthorization(AuthPolicies.Authenticated);

        group.MapPost("", async (
            StartRadioRequest request,
            ClaimsPrincipal user,
            [FromServices] RadioService service,
            [FromServices] PlaylistSongLookup playlists,
            [FromServices] IDisplayProjectionReadService display,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            if (!RadioSeedKinds.IsKnown(request.Kind))
            {
                return ApiErrors.BadRequest("A radio starts from a song, album, artist, playlist, genre or mood.");
            }

            var seed = new RadioSeedRequest(request.Kind, request.Id, request.Text);
            if (request.Kind == RadioSeedKinds.Playlist)
            {
                // A playlist the person may not open reads as one that does not exist.
                var opened = request.Id is { } playlistId ? await playlists.GetAsync(profileId, playlistId, ct).ConfigureAwait(false) : null;
                seed = seed with { Label = opened?.Name, SeedWorkIds = opened?.WorkIds };
            }

            var allowed = await display.LoadVisibleWorkIdsAsync(ct).ConfigureAwait(false);
            var batch = await service.StartAsync(profileId, seed, allowed, ct).ConfigureAwait(false);
            return batch is null ? ApiErrors.NotFound("There are no songs to start a radio from there.") : Results.Ok(ToDto(batch));
        })
        .WithName("StartMusicRadio")
        .WithSummary("Starts a radio from a song, album, artist, playlist, genre or mood and returns the first songs (the seed, then the next ones to keep ready).")
        .Produces<RadioBatchResponse>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.QueueWrite);

        group.MapPost("/{sessionId:guid}/next", async (
            Guid sessionId,
            int? count,
            ClaimsPrincipal user,
            [FromServices] RadioService service,
            [FromServices] IDisplayProjectionReadService display,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            var allowed = await display.LoadVisibleWorkIdsAsync(ct).ConfigureAwait(false);
            var batch = await service.NextAsync(profileId, sessionId, count, allowed, ct).ConfigureAwait(false);
            return batch is null ? ApiErrors.NotFound("That radio has ended. Start a new one.") : Results.Ok(ToDto(batch));
        })
        .WithName("GetNextMusicRadioSongs")
        .WithSummary("Returns the next songs for a running radio (10 by default). A song is not repeated within a radio; thumbs steer what comes next.")
        .Produces<RadioBatchResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.QueueWrite);

        group.MapDelete("/{sessionId:guid}", (Guid sessionId, ClaimsPrincipal user, [FromServices] RadioService service) =>
            ProfileId(user) is not { } profileId
                ? Unauthenticated()
                : service.End(profileId, sessionId) ? Results.NoContent() : ApiErrors.NotFound("That radio has already ended."))
        .WithName("EndMusicRadio")
        .WithSummary("Ends a running radio.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.QueueWrite);

        group.MapGet("/settings", async (ClaimsPrincipal user, [FromServices] RadioService service, CancellationToken ct) =>
            ProfileId(user) is not { } profileId
                ? Unauthenticated()
                : Results.Ok(new RadioSettingsDto { Variety = await service.GetVarietyAsync(profileId, ct).ConfigureAwait(false) }))
        .WithName("GetMusicRadioSettings")
        .WithSummary("Returns the active profile's radio choice: Familiar, Mixed (default) or Adventurous.")
        .Produces<RadioSettingsDto>()
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPut("/settings", async (SaveRadioSettingsRequest request, ClaimsPrincipal user, [FromServices] RadioService service, CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            if (!RadioService.IsKnownVariety(request.Variety))
            {
                return ApiErrors.BadRequest("The radio choice must be Familiar, Mixed or Adventurous.");
            }

            await service.SetVarietyAsync(profileId, request.Variety, ct).ConfigureAwait(false);
            return Results.Ok(new RadioSettingsDto { Variety = request.Variety });
        })
        .WithName("SaveMusicRadioSettings")
        .WithSummary("Saves the active profile's radio choice.")
        .Produces<RadioSettingsDto>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.ProgressWrite);
    }

    private static void MapInternetRadio(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/internet-radio").WithTags("Internet radio").RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("", async ([FromServices] InternetRadioService service, CancellationToken ct) =>
            Results.Ok(new InternetRadioStatusDto { Enabled = await service.IsEnabledAsync(ct).ConfigureAwait(false) }))
        .WithName("GetInternetRadioStatus")
        .WithSummary("Says whether the optional internet radio directory is turned on. It is off until an administrator turns it on.")
        .Produces<InternetRadioStatusDto>()
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPut("", async (SetInternetRadioEnabledRequest request, [FromServices] InternetRadioService service, CancellationToken ct) =>
        {
            await service.SetEnabledAsync(request.Enabled, ct).ConfigureAwait(false);
            return Results.Ok(new InternetRadioStatusDto { Enabled = request.Enabled });
        })
        .WithName("SetInternetRadioEnabled")
        .WithSummary("Turns internet radio on or off for the whole Library. On, it contacts the open Radio Browser directory for station searches, and the player contacts the stations.")
        .Produces<InternetRadioStatusDto>()
        .RequireEffectiveAdministrator();

        group.MapGet("/stations", async (
            string? name, string? tag, string? country, int? limit,
            [FromServices] InternetRadioService service, CancellationToken ct) =>
        {
            // Without a limit the directory's own configured default applies (config/music-radio.json).
            int? take = limit is null ? null : PagedRequest.From(null, limit, maxLimit: 100).Limit;
            var result = await service.SearchAsync(new InternetRadioQuery(name, tag, country, take), ct).ConfigureAwait(false);
            return Respond(result);
        })
        .WithName("SearchInternetRadioStations")
        .WithSummary("Searches the Radio Browser directory of free public stations by name, tag or country. Only works while internet radio is on.")
        .Produces<InternetRadioStationsResponse>()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status502BadGateway)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/favourites", async (ClaimsPrincipal user, [FromServices] InternetRadioService service, CancellationToken ct) =>
            ProfileId(user) is not { } profileId
                ? Unauthenticated()
                : Respond(await service.ListFavouritesAsync(profileId, ct).ConfigureAwait(false)))
        .WithName("ListInternetRadioFavourites")
        .WithSummary("Returns the active profile's favourite stations, newest first.")
        .Produces<InternetRadioStationsResponse>()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPut("/favourites", async (InternetRadioStationDto station, ClaimsPrincipal user, [FromServices] InternetRadioService service, CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            var outcome = await service.AddFavouriteAsync(profileId, ToStation(station), ct).ConfigureAwait(false);
            return outcome switch
            {
                InternetRadioOutcome.Ok => Results.NoContent(),
                InternetRadioOutcome.Disabled => TurnedOff(),
                _ => ApiErrors.BadRequest("A station needs an id, a name and an http or https stream address."),
            };
        })
        .WithName("AddInternetRadioFavourite")
        .WithSummary("Adds a station to the active profile's favourites.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapDelete("/favourites/{stationId}", async (string stationId, ClaimsPrincipal user, [FromServices] InternetRadioService service, CancellationToken ct) =>
            ProfileId(user) is not { } profileId
                ? Unauthenticated()
                : await service.RemoveFavouriteAsync(profileId, stationId, ct).ConfigureAwait(false)
                    ? Results.NoContent()
                    : ApiErrors.NotFound("That station is not one of your favourites."))
        .WithName("RemoveInternetRadioFavourite")
        .WithSummary("Removes a station from the active profile's favourites.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ProgressWrite);
    }

    private static IResult Respond(InternetRadioSearchResult result) => result.Outcome switch
    {
        InternetRadioOutcome.Ok => Results.Ok(new InternetRadioStationsResponse { Stations = [.. result.Stations.Select(ToDto)] }),
        InternetRadioOutcome.Disabled => TurnedOff(),
        _ => ApiErrors.Problem(StatusCodes.Status502BadGateway, "The radio directory could not be reached.", "Try again in a moment."),
    };

    private static IResult TurnedOff() =>
        ApiErrors.Forbidden("Internet radio is turned off. An administrator can turn it on.");

    private static Guid? ProfileId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var value) && value != Guid.Empty ? value : null;

    private static IResult Unauthenticated() =>
        ApiErrors.Problem(StatusCodes.Status401Unauthorized, "Authentication required.", "A trusted profile is required.");

    // ---- Mapping into the wire types ----

    private static MusicAnalysisProgressDto ToDto(SongAnalysisProgress progress) => new()
    {
        TotalSongs = progress.TotalSongs,
        Analysed = progress.Analysed,
        SoundAnalysisAvailable = progress.SoundAnalysisAvailable,
        IsComplete = progress.IsComplete,
    };

    private static MusicSongDto ToDto(MusicSongItem item) => new()
    {
        WorkId = item.WorkId,
        AssetId = item.AssetId,
        AlbumId = item.AlbumWorkId,
        Title = item.Title,
        Artist = item.Artist,
        Album = item.Album,
        CoverUrl = item.CoverUrl,
        Reasons = [.. item.Reasons],
        Score = item.Score,
    };

    private static SimilarSongsResponse ToDto(SimilarSongsResult result) => new()
    {
        Items = [.. result.Items.Select(ToDto)],
        TagsOnly = result.TagsOnly,
        Analysis = ToDto(result.Progress),
    };

    private static RadioBatchResponse ToDto(RadioBatch batch) => new()
    {
        SessionId = batch.SessionId,
        SeedKind = batch.SeedKind,
        SeedLabel = batch.SeedLabel,
        Variety = batch.Variety,
        Items = [.. batch.Items.Select(ToDto)],
        Analysis = ToDto(batch.Progress),
    };

    private static InternetRadioStationDto ToDto(InternetRadioStation station) => new()
    {
        StationId = station.StationUuid,
        Name = station.Name,
        StreamUrl = station.StreamUrl,
        HomepageUrl = station.HomepageUrl,
        FaviconUrl = station.FaviconUrl,
        Country = station.Country,
        Tags = station.Tags,
        Codec = station.Codec,
        BitrateKbps = station.BitrateKbps,
    };

    private static InternetRadioStation ToStation(InternetRadioStationDto dto) => new(
        dto.StationId, dto.Name, dto.StreamUrl, dto.HomepageUrl, dto.FaviconUrl, dto.Country, dto.Tags, dto.Codec, dto.BitrateKbps);
}
