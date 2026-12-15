using System.Text.RegularExpressions;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Persons;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;
using Tuvima.Wikidata;

namespace MediaEngine.Api.Endpoints;

internal static class PersonMatchEndpoint
{
    public static async Task<IResult> MatchAsync(
        Guid id, PersonMatchRequest request, IPersonRepository people, PersonEditorReadService editor,
        [FromServices] WikidataReconciler wikidata, [FromServices] IConfigurationLoader config,
        [FromServices] EditSessionAccessService access,
        HttpContext http, ILoggerFactory logs, CancellationToken ct)
    {
        var refusals = await access.FindRefusalsAsync(http, [id], ct);
        if (refusals.TryGetValue(id, out var reason))
        {
            return ApiErrors.Forbidden(reason);
        }

        var person = await people.FindByIdAsync(id, ct);
        if (person is null || person.IsGroup)
        {
            return Results.Ok(new PersonMatchResult("Choose an individual person to match."));
        }

        if (!string.IsNullOrWhiteSpace(person.WikidataQid))
        {
            return Results.Ok(new PersonMatchResult($"Already linked to {person.WikidataQid}.",
                Saved: request.Confirmation?.Qid == person.WikidataQid));
        }

        var input = request.Input?.Trim();
        if (string.IsNullOrEmpty(input) || input.Length > 1024)
        {
            return Results.Ok(new PersonMatchResult("Enter a Wikidata QID or a Wikipedia article URL."));
        }

        try
        {
            var language = config.LoadCore().Language?.Metadata ?? "en";
            var qid = input.ToUpperInvariant();
            var source = $"https://www.wikidata.org/wiki/{qid}";
            if (!Regex.IsMatch(qid, @"\AQ[1-9][0-9]{0,17}\z"))
            {
                if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                    !Regex.IsMatch(uri.Host, @"\A[a-z][a-z0-9-]{0,30}(\.m)?\.wikipedia\.org\z") ||
                    !uri.AbsolutePath.StartsWith("/wiki/", StringComparison.Ordinal))
                {
                    return Results.Ok(new PersonMatchResult("Use a QID or an HTTPS Wikipedia /wiki/ article link."));
                }

                language = uri.Host.Split('.')[0];
                var title = Uri.UnescapeDataString(uri.AbsolutePath[6..]);
                var resolved = await wikidata.Wikipedia.ResolveArticleQidAsync(language, title, ct);
                if (resolved is null || !Regex.IsMatch(resolved, @"\AQ[1-9][0-9]{0,17}\z"))
                {
                    return Results.Ok(new PersonMatchResult("This article has no unambiguous identity. Choose a specific person or enter their QID."));
                }

                qid = resolved;
                source = uri.GetLeftPart(UriPartial.Path);
            }

            var entities = await wikidata.Entities.GetEntitiesAsync([qid], language, ct);
            if (!entities.TryGetValue(qid, out var entity) || entity.Id != qid ||
                string.IsNullOrWhiteSpace(entity.Label) || !entity.Claims.TryGetValue("P31", out var types) ||
                !types.Any(c => c.Rank != "deprecated" && c.Value?.EntityId == "Q5"))
            {
                return Results.Ok(new PersonMatchResult($"{qid} could not be verified as a human. Check the article or QID."));
            }

            if (await people.FindByQidAsync(qid, ct) is { } existing && existing.Id != id)
            {
                return Results.Ok(new PersonMatchResult($"Already linked to {existing.Name}. Check the existing credit."));
            }

            var occupations = entity.Claims.GetValueOrDefault("P106", [])
                .Where(c => c.Rank != "deprecated").Select(c => c.Value?.EntityId).OfType<string>().Distinct().ToList();
            var labels = await wikidata.Labels.GetBatchAsync(occupations, language, cancellationToken: ct);
            var matchesName = entity.Aliases.Append(entity.Label).Contains(person.Name, StringComparer.OrdinalIgnoreCase);
            var warnings = new List<string>();
            if (!matchesName)
            {
                warnings.Add("The credited name differs from the name and aliases on Wikidata.");
            }

            if (person.Roles.Count > 0)
            {
                var englishLabels = language == "en" ? labels :
                    await wikidata.Labels.GetBatchAsync(occupations, "en", cancellationToken: ct);
                if (!person.Roles.Any(role => MediaEngine.Providers.Services.PersonReconciliationService
                    .OccupationMatchesRole(role, englishLabels.Values.OfType<string>())))
                {
                    warnings.Add("The listed occupations do not confirm the credited role. Check the source before saving.");
                }
            }
            var preview = new PersonMatchPreview(person.Name, string.Join(", ", person.Roles.Order()),
                qid, entity.Label, occupations.Count == 0 ? "Unknown occupation" :
                    string.Join(", ", occupations.Select(key => labels.GetValueOrDefault(key) ?? key)),
                language, source, warnings.Count == 0 ? null : string.Join(" ", warnings));
            if (request.Confirmation is null)
            {
                return Results.Ok(new PersonMatchResult("Check the name and occupation against the credit.", preview));
            }

            if (request.Confirmation != preview)
            {
                return Results.Ok(new PersonMatchResult("The credit or candidate changed. Preview the match again."));
            }

            var saved = await editor.LinkPersonAsync(id, preview, ct);
            return Results.Ok(new PersonMatchResult(saved ? $"Linked {person.Name} to {qid}." :
                "The credit or link changed. Reopen the person and try again.", Saved: saved));
        }
        catch (WikidataProviderException ex)
        {
            logs.CreateLogger("PersonMatch").LogWarning(ex, "Identity lookup failed for {PersonId}", id);
            return Results.Ok(new PersonMatchResult("The provider could not verify this identity. Try again later."));
        }
    }
}
