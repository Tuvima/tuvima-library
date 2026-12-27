using MediaEngine.Contracts.Details;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService
{
    internal sealed record Membership(string Name, HashSet<Guid> Allowed, Dictionary<Guid, string> Titles);

    internal async Task<GuideSettings?> SettingsAsync(Guid owner, Guid collection, GuideUpdate? update,
        Membership members, CancellationToken ct)
    {
        var store = new PersonalGuideStore(database);
        bool Current(Guid source, Guid target) => members.Titles.ContainsKey(source) && members.Titles.ContainsKey(target);
        if (update != null)
        {
            PersonalGuideStore.Connection? edit = null;
            if (update.Change is { } change)
            {
                if (change.Source == change.Target || change.Note?.Trim() is not { Length: <= 500 } note ||
                    !members.Allowed.Contains(change.Source) || !members.Allowed.Contains(change.Target) ||
                    note.Length > 0 && !Current(change.Source, change.Target))
                {
                    return null;
                }
                edit = new() { Source = change.Source, Target = change.Target, Note = note };
            }
            await store.SaveAsync(owner, collection, update.Enabled, edit, ct);
        }
        var choices = store.Read(owner, collection, null, ct)
            .Where(x => members.Allowed.Contains(x.Source) && members.Allowed.Contains(x.Target)).ToArray();
        return new GuideSettings(choices.Any(x => x.Enabled),
            choices.Select(x => new GuideChoice(x.Source, x.Target, x.Note, Current(x.Source, x.Target))).ToArray());
    }

    internal async Task<PersonalGuide[]> GuidesAsync(Guid owner, Guid work, Func<Guid, Task<Membership?>> membership, CancellationToken ct)
    {
        var store = new PersonalGuideStore(database);
        var guides = new List<PersonalGuide>();
        foreach (var group in store.Read(owner, null, work, ct).GroupBy(x => x.Collection))
        {
            if (await membership(group.Key) is not { } members || !members.Titles.ContainsKey(work))
            {
                continue;
            }
            foreach (var link in group)
            {
                if (members.Titles.TryGetValue(link.Target, out var title))
                {
                    guides.Add(new(group.Key, members.Name, work, link.Target, title, link.Note));
                }
            }
        }
        return [.. guides];
    }
}
