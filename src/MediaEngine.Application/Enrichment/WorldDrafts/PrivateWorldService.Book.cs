using System.Text.RegularExpressions;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService
{
    private const string ProperName = @"\p{Lu}[\p{Ll}\p{M}’'-]+(?: \p{Lu}[\p{Ll}\p{M}’'-]+)?";
    private const RegexOptions BookPatternOptions = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
    private const string SpeechVerb = @"(?:said|asked|replied|whispered|answered|shouted|murmured|cried|called out|exclaimed|muttered|répondit|demanda|murmura|dijo|preguntó|respondió|sagte|fragte|antwortete|disse|chiese|rispose|perguntou|respondeu)";
    private static readonly Regex Speech = new(
        @"\b(?<name>" + ProperName + @") " + SpeechVerb + @"\b", BookPatternOptions);
    private static readonly Regex Attribution = new(
        """[”’"»]\s+""" + SpeechVerb + " (?<name>" + ProperName + @")[.,!?]", BookPatternOptions);
    private static readonly Regex Place = new(
        @"\b(?:arrived in|lived in|lives in|walked through|returned to|stayed in|moved to|grew up in|was born in|settled in|traveled to|travelled to|streets of|city of|town of|" +
        @"arriva à|habitait à|retourna à|ville de|llegó a|vivía en|regresó a|ciudad de|wohnte in|lebte in|Stadt namens|" +
        @"arrivò a|viveva a|tornò a|città di|chegou a|morava em|voltou a|cidade de) (?<name>" +
        ProperName + @")\b", BookPatternOptions);

    private sealed record BookHints(List<LensMoment> Mentions, List<WorldLink> Links);

    private static async Task<BookHints?> ReadBookAsync(PrivateWorldStore store, WorldFile file, LensRequest request,
        SpoilerLevel level, Func<Guid, string, string, Task<IReadOnlyList<BookParagraph>>>? load, CancellationToken ct)
    {
        if (load is null || !request.Recall || !request.IncludePassages || file.Media != "Books" ||
            request.Source is { Kind: not "confirmed" } || request.FollowDevice != null || request.Locator is not { } locator ||
            TextOrder(locator, false) is null || file.Hash.Length != 64)
        {
            return null;
        }
        if (locator[..^1].Split(',') is [var common, var start, _])
        {
            locator = common + start + ")";
        }
        var paragraphs = await load(file.Work, file.Hash, locator);
        if (paragraphs.Count == 0)
        {
            return null;
        }

        var synopsis = level == SpoilerLevel.Everything ? store.BookSynopsis(file) : null;
        var term = request.Selection is { Length: <= 160 } selection ? selection.Trim() : "";
        var roles = new Dictionary<string, (string Role, string First, bool Repeated)>(StringComparer.Ordinal);
        var hints = new BookHints([], []);
        foreach (var paragraph in paragraphs)
        {
            ct.ThrowIfCancellationRequested();
            Collect(Speech, "character", paragraph);
            Collect(Attribution, "character", paragraph);
            Collect(Place, "setting", paragraph);
            if (term.Length > 0 && ContainsName(paragraph.Text, term))
            {
                var point = new PortableWorldPlacement("text", 0, paragraph.Locator);
                if (Reached(point, request))
                {
                    hints.Mentions.Add(new("Mention", term, point, "Book text"));
                }
            }
        }
        bool Selected(string name) => string.Equals(name, term, StringComparison.OrdinalIgnoreCase);
        // Reserve space for the selected name even late in a book with a large cast.
        foreach (var (name, evidence) in roles.OrderByDescending(pair => Selected(pair.Key)))
        {
            if (evidence.Role.Length == 0)
            {
                continue;
            }
            var corroborated = synopsis != null && ContainsName(synopsis, name);
            if (!corroborated && !evidence.Repeated)
            {
                continue;
            }
            var point = new PortableWorldPlacement("text", 0, evidence.First);
            if (!Reached(point, request))
            {
                continue;
            }

            // These are transient clues, never World edits, identity matches or appearances.
            var kind = evidence.Role == "setting" ? "place" : "individual";
            var source = corroborated ? "Book text · name also in description" : "Book text · repeated clue";
            var id = Hashing.DeterministicGuid($"lens-clue:{file.Asset:N}:{file.Hash}:{name}");
            var edge = Hashing.DeterministicGuid($"lens-clue-link:{id:N}:{kind}");
            hints.Links.Add(new(edge, file.Work, file.Label, "Possible " + evidence.Role, id, name,
                "work", source, "", Relation: "TextClue", Placement: point));
            hints.Links.Add(new(edge, id, name, "Mentioned in", file.Work, file.Label,
                kind, source, "", false, "TextClue", Placement: point));
            if (hints.Links.Count >= 48)
            {
                break;
            }
        }
        return hints;

        void Collect(Regex pattern, string role, BookParagraph paragraph)
        {
            foreach (Match match in pattern.Matches(paragraph.Text))
            {
                var name = match.Groups["name"].Value;
                if (name.Length > 64 || name is "He" or "She" or "They" or "It" or "We" or "You" or "Who" or "Someone"
                    or "Il" or "Elle" or "Ils" or "Elles" or "Él" or "Ella" or "Ellos" or "Er" or "Sie" or "Es"
                    or "Lui" or "Lei" or "Loro" or "Ele" or "Ela" or "Eles" or "Elas")
                {
                    continue;
                }
                if (roles.TryGetValue(name, out var old))
                {
                    roles[name] = (old.Role == role ? role : "", old.First, old.Repeated || old.First != paragraph.Locator);
                }
                else if (roles.Count < 128 || roles.Count == 128 && Selected(name))
                {
                    roles[name] = (role, paragraph.Locator, false);
                }
            }
        }
    }
}
