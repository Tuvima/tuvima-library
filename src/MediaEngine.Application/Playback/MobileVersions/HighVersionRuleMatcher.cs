using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Which films a High rule picks (spec D14). The filters are the ones of the Collections rule builder, so they are answered by the same
/// Engine-side evaluator Collections use (<see cref="CollectionRuleEvaluator"/>): library, folder, genre, tag, rating, added in the last N days and
/// On My List. The one filter Collections do not have, "resolution above 1080p", is read from the film's own picture facts. All filters must match.
/// "On My List" belongs to a profile, so a film matches when it matches every filter for at least one profile.
/// </summary>
public sealed class HighVersionRuleMatcher(IDatabaseConnection database, IProfileRepository profiles, TimeProvider clock)
{
    /// <summary>The films (by file) among <paramref name="films"/> that match every filter of <paramref name="filters"/>.</summary>
    public async Task<IReadOnlySet<Guid>> MatchAsync(
        IReadOnlyList<HighRuleFilter> filters, IReadOnlyList<MediaVersionFilmFacts> films, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(films);

        var candidates = films.AsEnumerable();
        if (filters.Any(filter => filter.Kind == HighRuleFilterKind.ResolutionAbove1080))
        {
            candidates = candidates.Where(film => film.HeightPx > 1080);
        }

        var predicates = filters.Select(ToPredicate).OfType<CollectionRulePredicate>().ToList();
        if (predicates.Count == 0)
        {
            return candidates.Select(film => film.AssetId).ToHashSet();
        }

        var definition = CollectionRuleDefinition.SingleGroup(predicates);
        var evaluator = new CollectionRuleEvaluator(database, clock);
        var matchingWorks = new HashSet<Guid>();
        if (CollectionRuleEvaluator.UsesPerProfileFields(definition))
        {
            foreach (var profile in await profiles.GetAllAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                matchingWorks.UnionWith(evaluator.Evaluate(definition, viewerProfileId: profile.Id));
            }
        }
        else
        {
            matchingWorks.UnionWith(evaluator.Evaluate(definition));
        }

        return candidates.Where(film => matchingWorks.Contains(film.WorkId)).Select(film => film.AssetId).ToHashSet();
    }

    private static CollectionRulePredicate? ToPredicate(HighRuleFilter filter) => filter.Kind switch
    {
        HighRuleFilterKind.Library => Predicate("library", "eq", filter.Value),
        HighRuleFilterKind.Folder => Predicate("file_location", "contains", filter.Value),
        HighRuleFilterKind.Genre => Predicate("genre", "eq", filter.Value),
        HighRuleFilterKind.Tag => Predicate("custom_tags", "eq", filter.Value),
        HighRuleFilterKind.Rating => Predicate("content_rating", "eq", filter.Value),
        HighRuleFilterKind.AddedInLastDays => filter.Days is > 0
            ? Predicate("added_within_days", "eq", filter.Days.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : null,
        HighRuleFilterKind.OnMyList => Predicate("on_my_list", "eq", "true"),
        _ => null,
    };

    private static CollectionRulePredicate? Predicate(string field, string op, string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : new CollectionRulePredicate { Field = field, Op = op, Value = value.Trim() };
}
