using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Authorization;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Endpoints;

internal static class PrivateWorldEndpoints
{
    public static void MapPrivateWorldEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/me/worlds").WithTags("Private Worlds")
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireEffectiveAdministrator();
        group.MapGet("/{title:guid}", (Guid title, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, null, ct)).WithName("ReadPrivateWorld").Produces<PrivateWorld>();
        group.MapPost("/{title:guid}", (Guid title, CrewEdit edit, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, edit, ct)).WithName("SavePrivateWorld").Produces<PrivateWorld>();
    }

    internal static async Task<IResult> HandleAsync(HttpContext http, Guid title, CrewEdit? edit, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        using var store = new PrivateWorldStore(services.GetRequiredService<IDatabaseConnection>());
        store.Observe();
        var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        if (actor.PrincipalKind != PrincipalKind.Human || !actor.IsEffectiveAdministrator || actor.ActiveProfileId is not Guid owner || store.Resolve(title, owner) is not { } file ||
            !Guid.TryParse(file.Library, out var library) || library == Guid.Empty ||
            await services.GetRequiredService<CatalogueResourceAuthorizationService>()
                .EvaluateAssetAsync(actor, file.Asset, ApplicationPermissionIds.MetadataWrite, ct) != CatalogueResourceAccess.Allowed ||
            await IngestionAvailability.IsUpdatingAsync(services.GetRequiredService<IDatabaseConnection>(), file.Work, ct))
        {
            return ApiErrors.NotFound("Title unavailable.");
        }

        var rows = store.Read(file, owner);
        var scope = new StoryAccount(owner, library, file.Work, file.Work);
        var result = Prepare(scope, file, rows, edit, DateTimeOffset.UtcNow, out var change);
        if (change is null ? !store.Unchanged : !await store.AppendAsync(file, owner, change, ct))
        {
            return Results.Ok(new PrivateWorld("", null, [], Error: "Refresh the title and compare your changes."));
        }
        return Results.Ok(result);
    }

    private static string Digest<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static PrivateWorld Prepare(StoryAccount scope, WorldFile file, IReadOnlyList<WorldChange> rows,
        CrewEdit? edit, DateTimeOffset now, out WorldChange? change)
    {
        change = null;
        var view = Project(scope, file, rows, now);
        if (edit == null)
        {
            return view;
        }

        var fingerprint = Digest(edit);
        var previous = rows.FirstOrDefault(r => r.Operation == edit.Operation);
        if (previous != null && previous.Fingerprint == fingerprint)
        {
            return view with { Receipt = previous.Operation };
        }

        if (previous != null || edit.Version != view.Version || edit.Operation == Guid.Empty)
        {
            return view with { Error = "This guide changed. Compare the current version before saving." };
        }

        var row = new WorldChange
        {
            Guide = rows.FirstOrDefault()?.Guide ?? Guid.NewGuid(),
            Operation = edit.Operation,
            Revision = (rows.LastOrDefault()?.Revision ?? 0) + 1,
            Accepted = now.ToString("O"),
            Fingerprint = fingerprint,
            Reverses = edit.Undo
        };
        if (edit.Undo is Guid undo)
        {
            if (!view.Links.Any(x => x.Id == undo))
            {
                return view with { Error = "Change unavailable." };
            }
        }
        else
        {
            if (!edit.Confirmed || edit.Type is not ("spacecraft" or "sailboat") ||
                edit.Role is not ("crew" or "captain" or "executive_officer" or "chief_engineer") ||
                !Valid(edit.Name, 80) || !Valid(edit.Vessel, 80) || !Valid(edit.Reference, 160) ||
                !(edit.Introduction ? edit.Reveal == null : edit.Reveal is >= 1 and <= 100))
            {
                return view with { Error = "Confirm both entries, a role, a source and when this is safe to show." };
            }

            var from = view.Links.Where(x => x.Type == "individual").ToArray();
            var to = view.Links.Where(x => x.Type != "individual").ToArray();
            if (!Matches(from, edit.Character, edit.Name!, "individual") ||
                !Matches(to, edit.Craft, edit.Vessel!, edit.Type))
            {
                return view with { Error = "Review matching entries and select an existing identity or use a distinct name." };
            }

            row = row with
            {
                Character = edit.Character ?? Guid.NewGuid(),
                Craft = edit.Craft ?? Guid.NewGuid(),
                Person = edit.Name!.Trim(),
                Vessel = edit.Vessel!.Trim(),
                Role = edit.Role,
                Kind = edit.Type,
                Citation = edit.Reference!.Trim(),
                Reveal = edit.Reveal
            };
            if (rows.Any(x => x.Character == row.Character && x.Craft == row.Craft &&
                x.Role == row.Role && x.Citation == row.Citation && !rows.Any(y => y.Reverses == x.Operation)))
            {
                return view with { Error = "This connection already has that reference." };
            }
        }
        change = row;
        return Project(scope, file, [.. rows, row], now) with { Receipt = row.Operation };
    }

    private static bool Valid(string? value, int length) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(char.IsControl);

    private static bool Matches(WorldLink[] options, Guid? selected, string name, string kind) =>
        selected == null ? !options.Any(x => string.Equals(x.Name.Normalize(), name.Trim().Normalize(), StringComparison.OrdinalIgnoreCase))
            : options.Any(x => x.From == selected && x.Name == name.Trim() && x.Type == kind);

    private static PrivateWorld Project(StoryAccount scope, WorldFile file, IReadOnlyList<WorldChange> rows, DateTimeOffset now)
    {
        var reversed = rows.Where(x => x.Reverses.HasValue).Select(x => x.Reverses).ToHashSet();
        var live = rows.Where(x => x.Reverses == null && !reversed.Contains(x.Operation)).ToArray();
        var entries = live.SelectMany(x => new[]
        {
            new GuideEntry(x.Character!.Value, scope, new("characters","individual"), x.Person!),
            new GuideEntry(x.Craft!.Value, scope, new("objects",x.Kind), x.Vessel!)
        }).DistinctBy(x => x.Id).ToDictionary(x => x.Id);
        var position = file.Position is >= 0 and <= 100 ? (long?)file.Position : null;
        var reader = new ReaderView(scope, file.Edition, position, now, entries.Keys.ToFrozenSet());
        var graph = new WorldConnections(new(scope, entries.Values), reader, live.Select(x =>
            new Assertion(scope, new(x.Character!.Value, Relation.Crew, x.Craft!.Value, x.Role),
                [new(x.Operation, x.Revision, x.Citation!, DateTimeOffset.MaxValue)], true,
                file.Edition, x.Reveal, x.Reveal == null)));
        var links = new List<WorldLink>();
        var byId = live.ToDictionary(x => x.Operation);
        foreach (var entry in entries.Values)
        {
            foreach (var link in graph.Links(entry.Id))
            {
                foreach (var source in link.Sources)
                {
                    links.Add(new(source.Source, entry.Id, entry.Name, link.Label, link.To, entries[link.To].Name,
                        entry.Class.Type!, source.Reference, byId[source.Source].Accepted));
                }
            }
        }

        var version = Digest(new { scope, file, last = rows.LastOrDefault()?.Operation });
        return new(version, links.Count == 0 ? null : rows[0].Guide, links.ToArray());
    }
}
