using System.Globalization;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Universe;

namespace MediaEngine.Web.Components.Universe;

public sealed record UniverseBookSeries(string? Author, bool Orbit, int Books, int Audio, DisplayCardDto First,
    IReadOnlyList<UniverseBookSeries.Group> Groups)
{
    public sealed record Entry(DisplayCardDto Card, int? Number, Guid? AudioId);
    public sealed record Group(string Label, IReadOnlyList<Entry> Items);

    // Keep the standard shelves for partial runs, mixed worlds and missing-title placeholders.
    public static UniverseBookSeries? From(UniversePageDto page)
    {
        if (page.Detail.Shelves is not [var shelf] || page.Standalone is { Items.Count: > 0 }
            || page.Missing.Any(m => m.MissingCount > 0) || shelf.ItemCount != shelf.Shelf.Items.Count
            || shelf.AlsoInThisWorldCount != (shelf.AlsoInThisWorld?.Items.Count ?? 0))
        {
            return null;
        }

        var cards = shelf.Shelf.Items.Concat(shelf.AlsoInThisWorld?.Items ?? []).ToList();
        if (cards.Any(c => c.MediaType is not ("Book" or "Audiobook") || c.WorkId is null))
        {
            return null;
        }

        var audio = cards.Where(c => c.MediaType == "Audiobook").Select(c => c.WorkId).ToHashSet();
        var books = new List<Entry>();
        var more = new List<Entry>();
        foreach (var card in cards.Where(c => c.MediaType == "Book"))
        {
            var position = card.Badges.FirstOrDefault(b => b.Kind == "series-position")?.Label;
            var paired = card.Actions.FirstOrDefault(a => a.Type == "audio-edition")?.WorkId;
            var numbered = decimal.TryParse(position, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                && n is > 0 and <= int.MaxValue && decimal.Truncate(n) == n;
            (numbered ? books : more).Add(new Entry(card, numbered ? (int)n : null, audio.Remove(paired) ? paired : null));
        }

        if (books.Count == 0)
        {
            return null;
        }

        List<Group> groups = [new("Explorer_Main", books)];
        if (more.Count > 0)
        {
            groups.Add(new("Explorer_More", more));
        }

        if (audio.Count > 0)
        {
            groups.Add(new("Explorer_Recordings", cards.Where(c => audio.Contains(c.WorkId))
                .Select(c => new Entry(c, null, null)).ToList()));
        }

        var authors = cards.Where(c => c.MediaType == "Book").Select(c => c.ListMetadata?.Author)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var orbit = cards.SelectMany(c => c.Genres).Any(g => g.Equals("Science fiction", StringComparison.OrdinalIgnoreCase)
            || g.Equals("Space opera", StringComparison.OrdinalIgnoreCase));
        return new UniverseBookSeries(authors.Count == 1 ? authors[0] : null, orbit, books.Count + more.Count,
            cards.Count(c => c.MediaType == "Audiobook"), books[0].Card, groups);
    }
}
