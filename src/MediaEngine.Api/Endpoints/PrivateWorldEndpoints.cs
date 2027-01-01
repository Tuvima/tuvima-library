using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.Playback;
using MediaEngine.Application.Reading;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion;
using Microsoft.AspNetCore.Authorization;

namespace MediaEngine.Api.Endpoints;

internal static partial class PrivateWorldEndpoints
{
    public static void MapPrivateWorldEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/me/guides/{collection:guid}", (Guid collection, HttpContext http, CancellationToken ct) =>
            SettingsAsync(collection, null, http, ct))
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.LibraryRead)
            .WithName("ReadPersonalGuide").Produces<GuideSettings>();
        app.MapPost("/api/v1/me/guides/{collection:guid}", (Guid collection, GuideUpdate update, HttpContext http, CancellationToken ct) =>
            SettingsAsync(collection, update, http, ct))
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.ProgressWrite)
            .WithName("UpdatePersonalGuide").Produces<GuideSettings>();
        var group = app.MapGroup("/api/v1/me/worlds").WithTags("Private Worlds")
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireEffectiveAdministrator();
        app.MapGet("/api/v1/me/lens", BrowseAsync)
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.LibraryRead)
            .WithName("BrowseLocalWorlds").Produces<PrivateWorld>();
        app.MapPost("/api/v1/companion/lens/{asset:guid}", BeaconAsync)
            .RequireClientScope(ClientApiScopes.QueueRead)
            .RequireClientScope(ClientApiScopes.LibraryRead)
            .RequireClientScope(ClientApiScopes.ProgressRead)
            .RequireClientScope(ClientApiScopes.PlaybackRead)
            .WithName("ReadBeaconLens").Produces<LensView>();
        app.MapPost("/api/v1/me/lens/{asset:guid}", LensAsync)
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.LibraryRead)
            .WithName("ReadLocalLens").Produces<LensView>();
        app.MapPost("/api/v1/me/lens/{asset:guid}/copy", CopyAsync)
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.ProgressWrite)
            .WithName("CopyLensBookmark").Produces<bool>();
        group.MapPost("/{asset:guid}/transfer", TransferAsync).WithName("TransferLocalWorld").Produces<PrivateWorld>();
        group.MapGet("/", (HttpContext http, CancellationToken ct) =>
            HandleAsync(http, null, null, ct)).WithName("ListPrivateWorlds").Produces<PrivateWorld>();
        group.MapGet("/{title:guid}", (Guid title, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, null, ct)).WithName("ReadPrivateWorld").Produces<PrivateWorld>();
        group.MapPost("/{title:guid}/draft", (Guid title, WorldDraftCommand command, HttpContext http, CancellationToken ct) =>
            DraftAsync(http, title, command, ct)).WithName("PrivateWorldDraft").Produces<WorldDraftView>();
        group.MapPost("/{title:guid}", (Guid title, CrewEdit edit, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, edit, ct)).WithName("SavePrivateWorld").Produces<PrivateWorld>();
    }

    private static async Task<IResult> BrowseAsync(Guid? title, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        if (actor.PrincipalKind != PrincipalKind.Human || actor.ActiveProfileId is not Guid owner)
        {
            return ApiErrors.NotFound("Profile unavailable.");
        }

        var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        async Task<bool> Access(Guid asset) =>
            await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.PlaybackRead, ct) == CatalogueResourceAccess.Allowed;
        var level = await services.GetRequiredService<IUserPlaybackSettingsService>().GetSpoilerLevelAsync(owner, ct);
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        var result = await service.BrowseAsync(title, owner, Access, level, ct);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result);
    }

    internal static LensRequest? LivePosition(CompanionDeviceListDto snapshot, Guid asset, BeaconRequest request)
    {
        if (snapshot.ProfileId != request.Profile || string.IsNullOrWhiteSpace(request.Device) || asset == Guid.Empty)
        {
            return null;
        }
        var matches = snapshot.Devices.Where(x => x.DeviceId == request.Device).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].AssetId != asset ||
            matches[0].PlaybackState is not ("playing" or "paused") ||
            !double.IsFinite(matches[0].PositionSeconds) || matches[0].PositionSeconds < 0)
        {
            return null;
        }

        var seconds = matches[0].PositionSeconds;
        var duration = matches[0].DurationSeconds;
        double? percent = duration is > 0 && double.IsFinite(duration.Value) && seconds <= duration
            ? seconds / duration * 100 : null;
        return new(request.Profile, percent, request.Reveal, seconds, FollowDevice: request.Device,
            Recall: request.Recall, Selection: request.Selection);
    }

    private static Task<IResult> BeaconAsync(Guid asset, BeaconRequest request, HttpContext http, CancellationToken ct) =>
        FollowAsync(asset, request, PrincipalKind.DelegatedUserClient, http, ct);

    private static async Task<IResult> FollowAsync(Guid asset, BeaconRequest request, PrincipalKind expected, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        if (actor.PrincipalKind != expected || actor.ActiveProfileId != request.Profile)
        {
            return ApiErrors.NotFound("Session unavailable.");
        }

        if (request.Source is not null)
        {
            // A temporary lookup is independent of a live device and carries no Notebook permissions.
            if (request.Source.ByWork)
            {
                var choices = (await services.GetRequiredService<IViewerAccessService>().GetVisibleWorksAsync(ct))
                    .Where(row => row.WorkId == asset && !row.IsUpdatingDetails).Select(row => row.AssetId)
                    .Distinct().Take(2).ToArray();
                if (choices.Length != 1)
                {
                    return ApiErrors.NotFound("Choose a specific edition.");
                }

                asset = choices[0];
            }
            var lookup = new LensRequest(request.Profile, Reveal: request.Reveal, Recall: request.Recall,
                Selection: request.Selection, Source: request.Source);
            var preview = await ActivatorUtilities.CreateInstance<PrivateWorldService>(services).LensAsync(asset, lookup, Access,
                () => services.GetRequiredService<IUserPlaybackSettingsService>().GetSpoilerLevelAsync(request.Profile, ct), ct);
            return preview == null ? ApiErrors.NotFound("Position unavailable.") : Results.Ok(preview);
        }

        var sessions = services.GetRequiredService<ICompanionSessionService>();
        var player = services.GetRequiredService<PlayerService>();
        async Task<(LensRequest? Position, Guid? Origin)> Current()
        {
            var snapshot = await sessions.GetDevicesAsync(request.Profile, ct);
            var position = LivePosition(snapshot, asset, request);
            return position == null ? (null, null) : (position,
                player.LaunchCollection(request.Profile, snapshot.Devices.Single(x => x.DeviceId == request.Device)));
        }
        async Task<bool> Access() => await services.GetRequiredService<CatalogueResourceAuthorizationService>()
            .EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.PlaybackRead, ct) == CatalogueResourceAccess.Allowed;

        var (place, origin) = await Current();
        if (place == null)
        {
            return ApiErrors.NotFound("Session unavailable.");
        }

        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        var result = await service.LensAsync(asset, place, Access,
            () => services.GetRequiredService<IUserPlaybackSettingsService>().GetSpoilerLevelAsync(request.Profile, ct), ct, RecapInterval(services));
        if (result is { Work: var work } && work != Guid.Empty)
        {
            // Only performer names from this authorized title, never roles from later episodes.
            var credits = await services.GetRequiredService<IPersonCreditReadService>().BuildForWorkAsync(work, ct);
            result = result with
            {
                Guides = await service.GuidesAsync(request.Profile, work, id => MembersAsync(services, request.Profile, id, ct), ct),
                Cast = credits.Select(x => x.Name.Trim()).Where(x => x.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray()
            };
        }

        var (live, currentOrigin) = await Current();
        if (result == null || live == null || live.Seconds < place.Seconds ||
            place.Percent != null && (live.Percent == null || live.Percent < place.Percent))
        {
            return ApiErrors.NotFound("Session unavailable.");
        }

        // Never disclose an unverified launch hint or infer one from the list of memberships.
        return Results.Ok(result with
        {
            InitialGuide = origin == currentOrigin && result.Guides?.Any(x => x.Collection == origin) == true ? origin : null
        });
    }

    // Provisional local invitation interval. Zero disables the prompt without disabling on-demand recaps.
    private static int RecapInterval(IServiceProvider services) =>
        int.TryParse(services.GetService<IConfiguration>()?["Lens:RecapAfterDays"], out var days) && days >= 0 ? days : 7;

    private static async Task<IResult> LensAsync(Guid asset, LensRequest request, HttpContext http, CancellationToken ct)
    {
        if (request.FollowDevice is { } device)
        {
            return await FollowAsync(asset, new(request.Profile, device, request.Reveal, request.Recall, request.Selection, request.Source),
                PrincipalKind.Human, http, ct);
        }
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        async Task<bool> Access()
        {
            var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.ActiveProfileId == request.Profile &&
                await services.GetRequiredService<CatalogueResourceAuthorizationService>()
                    .EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.PlaybackRead, ct) == CatalogueResourceAccess.Allowed;
        }
        // Private passages stay on the signed-in Library dashboard. Neither Beacon nor
        // followed devices can opt in, even if a caller supplies additional fields.
        if (request.IncludePassages && !(await services.GetRequiredService<IAuthorizationService>()
                .AuthorizeAsync(http.User, http, AuthPolicies.DashboardInteractive)).Succeeded)
        {
            request = request with { IncludePassages = false };
        }
        // Only requested for a reached Notebook correction from a different copy.
        // Use the same authorized source set as Notebook, including the open edition.
        async Task<IReadOnlySet<Guid>> NotebookCopies(Guid work)
        {
            var viewer = services.GetRequiredService<IViewerAccessService>();
            if (!await Access() ||
                await services.GetRequiredService<CatalogueResourceAuthorizationService>().IsVaultItemAsync(work, ct) ||
                !(await viewer.GetVisibleWorksAsync(ct)).Any(row => row.WorkId == work))
            {
                return new HashSet<Guid>();
            }
            var catalogue = await viewer.GetCatalogueAsync(ct);
            var copies = await services.GetRequiredService<PlayerCatalogueScope>().AssetsAsync(ct);
            return copies.Where(row => row.WorkId == work && catalogue.CanSeeAsset(row.AssetId))
                .Select(row => row.AssetId).ToHashSet();
        }

        async Task<IReadOnlyList<BookParagraph>> Book(Guid work, string hash, string locator)
        {
            if (await services.GetRequiredService<CatalogueResourceAuthorizationService>().IsVaultItemAsync(work, ct))
            {
                return [];
            }
            var media = await services.GetRequiredService<IMediaAssetRepository>().FindByIdAsync(asset, ct);
            if (media is null || media.ContentHash != hash || !Path.IsPathFullyQualified(media.FilePathRoot) ||
                !string.Equals(Path.GetExtension(media.FilePathRoot), ".epub", StringComparison.OrdinalIgnoreCase))
            {
                return [];
            }
            try
            {
                await using var stream = new FileStream(media.FilePathRoot, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (stream.Length is <= 0 or > AssetHasher.FullReadLimitBytes)
                {
                    return [];
                }
                var bytes = new byte[stream.Length];
                await stream.ReadExactlyAsync(bytes, ct);
                return KoReaderEpubPoint.Earlier(bytes, hash, locator, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
        var result = await service.LensAsync(asset, request, Access,
            () => services.GetRequiredService<IUserPlaybackSettingsService>().GetSpoilerLevelAsync(request.Profile, ct),
            ct, RecapInterval(services), Book, NotebookCopies);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result with
        {
            Guides = await service.GuidesAsync(request.Profile, result.Work, id => MembersAsync(services, request.Profile, id, ct), ct)
        });
    }

    private static async Task<IResult> CopyAsync(Guid asset, LensCopy copy, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        async Task<bool> Access()
        {
            var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
            var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
            return actor.PrincipalKind == PrincipalKind.Human && actor.ActiveProfileId == copy.Profile &&
                await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.PlaybackRead, ct) == CatalogueResourceAccess.Allowed &&
                await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.ProgressWrite, ct) == CatalogueResourceAccess.Allowed;
        }
        return Results.Ok(await service.CopyAsync(asset, copy, Access, ct));
    }

    private static async Task<IResult> TransferAsync(Guid asset, WorldTransfer transfer, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        async Task<Guid?> Authorize()
        {
            var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.IsEffectiveAdministrator &&
                await services.GetRequiredService<CatalogueResourceAuthorizationService>()
                    .EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.MetadataWrite, ct) == CatalogueResourceAccess.Allowed
                ? actor.ActiveProfileId : null;
        }
        var result = await service.TransferAsync(asset, transfer, Authorize, ct);
        return result == null ? ApiErrors.NotFound("Transfer unavailable.") : Results.Ok(result);
    }

    internal static async Task<IResult> DraftAsync(HttpContext http, Guid title, WorldDraftCommand command, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var simulation = services.GetService<IWorldDraftSimulation>();
        var production = services.GetService<WorldDraftRuntime>() ??
            (services.GetService<WorldRuntimeHost>() is { } host && host.Active(WorldPurpose.Draft) ? host.Drafts() : null);
        IWorldDraftAccess? runtime = production == null ? simulation : simulation == null && production.Enabled ? production : null;
        if (runtime == null)
        {
            return Results.Ok(new WorldDraftView("Unavailable"));
        }
        var resolver = services.GetRequiredService<IRequestAuthorityResolver>();
        var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        RequestAuthority? actor = null;
        async Task<Guid?> Owner()
        {
            actor = await resolver.ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.IsEffectiveAdministrator ? actor.ActiveProfileId : null;
        }
        async Task<bool> CanEdit(Guid asset) => actor != null &&
            await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.MetadataWrite, ct) == CatalogueResourceAccess.Allowed;
        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        if (command.Action is "Capabilities" or "Sample")
        {
            if (title != Guid.Empty || simulation is not WorldDraftSimulation fixture || await Owner() is not Guid profile)
            {
                return ApiErrors.NotFound("Unavailable.");
            }

            var report = fixture.Inspect(profile, clock.GetUtcNow());
            if (report == null)
            {
                return Results.Ok(new WorldDraftView("Unavailable"));
            }

            if (command.Action == "Sample")
            {
                var ok = command.Confirmed && command.Connection != null &&
                    await fixture.CheckAsync(profile, command.Connection, clock.GetUtcNow(), ct);
                report = report with { Reason = ok ? "Passed" : "Check" };
            }
            return Results.Ok(report);
        }
        var service = ActivatorUtilities.CreateInstance<WorldDraftService>(services, runtime, clock);
        var result = await service.ExecuteAsync(title, command, Owner, CanEdit, ct);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result);
    }

    internal static async Task<IResult> HandleAsync(HttpContext http, Guid? title, CrewEdit? edit, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        var resolver = services.GetRequiredService<IRequestAuthorityResolver>();
        var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        RequestAuthority? actor = null;
        async Task<Guid?> Owner()
        {
            actor = await resolver.ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.IsEffectiveAdministrator ? actor.ActiveProfileId : null;
        }
        async Task<bool> CanEdit(Guid asset) => actor != null &&
            await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.MetadataWrite, ct) == CatalogueResourceAccess.Allowed;

        var result = await service.ExecuteAsync(title, edit, Owner, CanEdit, ct);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result);
    }
}
