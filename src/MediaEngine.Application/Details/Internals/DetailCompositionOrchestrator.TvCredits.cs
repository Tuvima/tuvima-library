using MediaEngine.Application.Artwork;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;
namespace MediaEngine.Application.Details.Internals;

internal sealed partial class DetailCompositionOrchestrator
{
    private async Task<IReadOnlyList<CreditGroupViewModel>> BuildTvCreditsAsync(Guid id, CancellationToken ct, IReadOnlySet<string>? owned = null)
    {
        var episodes = await new TvEpisodeCreditRepository(_db).ReadAsync(id, ct);
        if (owned is not null)
        {
            episodes = episodes.Where(e => owned.Contains(e.WorkId.ToString("D"))).ToList();
        }

        var entries = episodes.SelectMany(e => e.Credits.Select(c => (Episode: e, Credit: c))).ToList();
        if (owned is not null)
        {
            // Season evidence can supply a season label, never an episode credit or playable episode.
            entries.AddRange(episodes.SelectMany(e => e.SeasonDirectors.Select(c => (Episode: e with { Episode = 0 }, Credit: c)))
                .DistinctBy(x => (x.Episode.Season, x.Credit.PersonId)));
        }
        var billed = entries.Where(x => x.Credit.Job == "Actor")
            .OrderBy(x => x.Credit.Order).Select(x => x.Credit.PersonId).Distinct().Take(20).ToHashSet();
        entries.RemoveAll(x => x.Credit.Job == "Actor" && !billed.Contains(x.Credit.PersonId));
        var people = (await _persons.FindByNamesAsync(entries.Select(x => x.Credit.Name).Distinct(), ct))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        var credits = entries
            .GroupBy(x => (x.Credit.PersonId, x.Credit.Job, x.Credit.Character))
            .Select(group =>
            {
                var credit = group.First().Credit;
                people.TryGetValue(credit.Name, out var person);
                return new EntityCreditViewModel
                {
                    EntityId = person?.Id.ToString("D") ?? $"tmdb:{credit.PersonId}",
                    EntityType = RelatedEntityType.Person,
                    DisplayName = credit.Name,
                    PrimaryRole = credit.Job,
                    CharacterName = credit.Character,
                    ImageUrl = person is not null && !string.IsNullOrWhiteSpace(person.LocalHeadshotPath)
                        ? ApiImageUrls.BuildPersonHeadshotUrl(person.Id, person.LocalHeadshotPath, null) : null,
                    SortOrder = credit.Order,
                    FallbackInitials = Initials(credit.Name),
                    SourceName = "TMDB",
                    SourceId = credit.PersonId,
                    EpisodeCoverage = group.Where(x => x.Episode.Episode > 0).Select(x => $"S{x.Episode.Season} E{x.Episode.Episode}").Distinct().ToList(),
                    Seasons = group.Select(x => x.Episode.Season).Distinct().Order().ToList(),
                };
            }).ToList();
        return credits.GroupBy(c => TvCreditGroup(c.PrimaryRole)).Select(group => new CreditGroupViewModel
        {
            GroupType = group.Key,
            Title = group.Key == CreditGroupType.Cast ? "Cast" : group.Key == CreditGroupType.CreativeTeam ? "Crew" : group.Key.ToString(),
            Credits = group.OrderBy(c => c.SortOrder).ThenBy(c => c.DisplayName).ToList(),
            IsInitiallyExpanded = true,
        }).OrderBy(g => g.GroupType).ToList();
    }

    private async Task<IReadOnlyList<CreditGroupViewModel>> ApplyShowPeopleAsync(
        IReadOnlyList<CreditGroupViewModel> groups, IReadOnlyDictionary<string, string> overrides, CancellationToken ct)
    {
        var result = groups.ToList();
        foreach (var (key, role, type) in new[] { ("show_cast", "Actor", CreditGroupType.Cast), ("show_creators", "Creator", CreditGroupType.CreativeTeam) })
        {
            if (!overrides.TryGetValue(key, out var value))
            {
                continue;
            }

            var names = value.Split([',', ';', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var people = (await _persons.FindByNamesAsync(names, ct)).GroupBy(person => person.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
            var prior = result.FirstOrDefault(group => group.GroupType == type);
            var credits = new List<EntityCreditViewModel>();
            foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase).Take(type == CreditGroupType.Cast ? 20 : int.MaxValue))
            {
                var existing = prior?.Credits.Where(credit => credit.PrimaryRole == role && string.Equals(credit.DisplayName, name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (existing is { Count: > 0 })
                {
                    credits.AddRange(existing);
                    continue;
                }

                people.TryGetValue(name, out var person);
                credits.Add(new EntityCreditViewModel
                {
                    EntityId = person?.Id.ToString("D") ?? string.Empty,
                    EntityType = RelatedEntityType.Person,
                    DisplayName = name,
                    PrimaryRole = role,
                    FallbackInitials = Initials(name),
                    ImageUrl = person is not null && !string.IsNullOrWhiteSpace(person.LocalHeadshotPath)
                        ? ApiImageUrls.BuildPersonHeadshotUrl(person.Id, person.LocalHeadshotPath, null) : null,
                });
            }
            if (prior is not null)
            {
                result.Remove(prior);
                if (type == CreditGroupType.CreativeTeam)
                {
                    credits.AddRange(prior.Credits.Where(credit => credit.PrimaryRole != role));
                }
            }
            result.Add(new CreditGroupViewModel { GroupType = type, Title = prior?.Title ?? (type == CreditGroupType.Cast ? "Cast" : "Creators"), Credits = credits });
        }
        return result.OrderBy(group => group.GroupType).ToList();
    }

    private static CreditGroupType TvCreditGroup(string job) => job switch
    {
        "Actor" => CreditGroupType.Cast,
        "Director" => CreditGroupType.Directors,
        "Writer" or "Screenplay" or "Teleplay" or "Story" => CreditGroupType.Writers,
        "Producer" or "Executive Producer" or "Co-Producer" => CreditGroupType.Producers,
        _ => CreditGroupType.CreativeTeam,
    };
}
