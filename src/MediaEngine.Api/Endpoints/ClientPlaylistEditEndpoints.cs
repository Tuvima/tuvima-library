using System.Text.Json;
using MediaEngine.Api.Security;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;

namespace MediaEngine.Api.Endpoints;

public static class ClientPlaylistEditEndpoints
{
    public static IEndpointRouteBuilder MapClientPlaylistEditEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/playlists/edit", EditAsync)
            .WithName("EditClientPlaylist")
            .WithTags("Playlists (client)")
            .WithSummary("Load or edit a private playlist for the consenting paired profile.")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4 * 1024 * 1024))
            .Produces<PlaylistEditResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .RequireClientScope(ClientApiScopes.PlaylistsWrite);
        return app;
    }

    private static async Task<IResult> EditAsync(PlaylistEditRequest request, HttpContext http,
        IRequestAuthorityResolver resolver, IProfileRepository profiles, IPlaylistRepository playlists,
        IDisplayProjectionReadService display, IVaultLibraryRepository vault, CancellationToken ct)
    {
        var authority = await resolver.ResolveAsync(http, ct);
        if (authority.PrincipalKind != PrincipalKind.DelegatedUserClient || authority.ActiveProfileIsRestricted
            || authority.ActiveProfileId is not { } profileId || profileId != request.ProfileId
            || !await new ClientScopeFilter(ClientApiScopes.LibraryRead).IsAllowedAsync(http)
            || await profiles.GetByIdAsync(profileId, ct) is not { IsKidsProfile: false })
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (request.Action is not ("load" or "save" or "create" or "queue" or "search" or "delete" or "restore")
            || request.Id == Guid.Empty || request.Search is { Length: > 150 }
            || (request.Action is "save" or "delete" or "restore" && request.Revision is not { Length: 64 }))
            return Results.BadRequest();

        var visible = await display.LoadWorksAsync(ct);
        var songs = PlaylistM3u.Songs(visible, await vault.GetIdsAsync(ct));
        if (request.Action == "queue")
        {
            if (request.AssetIds is not { Count: > 0 and <= 50000 } assets)
                return Results.BadRequest();
            var byAsset = visible.Where(row => row.AssetId != Guid.Empty && songs.ContainsKey(row.WorkId))
                .GroupBy(row => row.AssetId).ToDictionary(group => group.Key, group => group.First().WorkId);
            if (assets.Any(asset => !byAsset.ContainsKey(asset)))
                return Results.NotFound();
            var tracks = assets.Select(asset => new PlaylistSongChoice(byAsset[asset], songs[byAsset[asset]])).ToArray();
            return Results.Ok(new PlaylistEditResponse(request.Id, "Saved queue", "", false, tracks, []));
        }
        if (request.Action == "search")
        {
            var term = request.Search?.Trim() ?? "";
            var results = songs.Where(pair => pair.Value.Length > 0 && pair.Value.Contains(term, StringComparison.OrdinalIgnoreCase))
                .OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
                .Take(40).Select(pair => new PlaylistSongChoice(pair.Key, pair.Value)).ToArray();
            return Results.Ok(new PlaylistEditResponse(request.Id, "", "", false, results, []));
        }

        PersonalPlaylist? desired = null;
        if (request.Action is "save" or "create")
        {
            var name = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 150 || name.Any(char.IsControl)
                || request.WorkIds is not { Count: <= 50000 } works || request.Rules is not { Count: <= 12 } rules
                || rules.Any(rule => !Valid(rule)) || (works.Count > 0 && rules.Count > 0))
                return Results.BadRequest();
            var definition = rules.Count == 0 ? null : Definition(rules);
            desired = new PersonalPlaylist(name, definition is null ? null : JsonSerializer.Serialize(definition),
                definition is null ? null : CollectionRuleEvaluator.ComputeRuleHash(definition), works);
        }

        var result = await playlists.EditPersonalAsync(profileId, request.Id, request.Action, request.Revision, desired, songs, ct);
        if (result.Conflict)
            return Results.Conflict();
        if (result.State is not { } state)
            return Results.NotFound();
        var conditions = ReadConditions(state.RuleJson);
        if (conditions is null)
            return Results.UnprocessableEntity();

        return Results.Ok(new PlaylistEditResponse(request.Id, state.Name, result.Revision!, result.Deleted,
            state.WorkIds.Select(id => new PlaylistSongChoice(id, songs[id])).ToArray(), conditions));
    }

    private static bool Valid(PlaylistCondition? rule) =>
        rule is not null && !string.IsNullOrWhiteSpace(rule.Value) && rule.Value.Length <= 150
        && !rule.Value.Any(char.IsControl) && (rule.Field == "year"
            ? rule.Op is "eq" or "gte" or "lte" && int.TryParse(rule.Value, out var year) && year is > 0 and <= 9999
            : rule.Field is "title" or "genre" or "artist" or "album" or "composer" && rule.Op is "eq" or "contains");

    private static CollectionRuleDefinition Definition(IReadOnlyList<PlaylistCondition> rules)
    {
        var definition = CollectionRuleDefinition.SingleGroup([
            new CollectionRulePredicate { Field = "media_type", Op = "eq", Value = "Music" },
            ..rules.Select(r => new CollectionRulePredicate { Field = r.Field, Op = r.Op, Value = r.Value.Trim() })]);
        definition.Groups[0].Id = "mobile";
        return definition;
    }

    // Reject advanced dashboard groups, disjunctions or multi-value conditions rather than flattening them.
    private static PlaylistCondition[]? ReadConditions(string? json)
    {
        if (json is null)
            return [];
        try
        {
            var definition = CollectionRuleEvaluator.ParseDefinition(json);
            if (definition.Groups is not [{ MatchMode: "all", Conditions: var conditions }]
                || conditions.Count is < 2 or > 13 || conditions.Any(c => c.Values is { Length: > 0 })
                || conditions.Count(c => c is { Field: "media_type", Op: "eq", Value: "Music" }) != 1)
                return null;
            var rules = conditions.Where(c => c.Field != "media_type")
                .Select(c => new PlaylistCondition(c.Field, c.Op, c.Value ?? "")).ToArray();
            return rules.All(Valid) ? rules : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
