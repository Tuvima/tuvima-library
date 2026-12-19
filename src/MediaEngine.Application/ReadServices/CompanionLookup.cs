using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.ReadServices;

/// <summary>Only answer from the already authorized context. No scene, viewing history or guide inference.</summary>
public static class CompanionLookup
{
    public static CompanionAnswer Answer(CompanionContextDto context, string question)
    {
        var work = context.WorkId;
        var text = string.Join(' ', question.Trim().TrimEnd('?', '.', '!').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var normalized = text.ToLowerInvariant();
        if (normalized is "where am i" or "what is this" or "what am i watching" or "what am i reading" or "what am i listening to")
        {
            return new(work, "title", context.ShowTitle ?? context.Title, Source: context.PositionLabel);
        }
        if (normalized is "who is this" or "who is that" or "who is on screen" or "who's on screen" or "who is here")
        {
            return new(work, "unidentified", Choices: context.Cast);
        }
        if (normalized is "cast" or "who is in the cast" or "who's in the cast" or "who is in this")
        {
            return new(work, context.Cast.Count == 0 ? "missing" : "cast", Choices: context.Cast);
        }
        var role = false;
        foreach (var prefix in new[] { "who plays ", "who played ", "who voices ", "who is ", "who's " })
        {
            if (!normalized.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }
            role = prefix is "who plays " or "who played " or "who voices ";
            text = text[prefix.Length..];
            break;
        }

        var available = context.WhosHere.Characters.Where(x => x.Visibility == CompanionCharacterVisibility.Shown).ToList();
        var matches = available.Where(x => x.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0 && text.Length >= 3)
        {
            matches = available.Where(x => x.Name.Split(' ').Contains(text, StringComparer.OrdinalIgnoreCase)).ToList();
        }
        if (matches.Count > 1)
        {
            return new(work, "ambiguous", Choices: matches.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        if (matches.Count == 1)
        {
            var match = matches[0];
            if (!string.IsNullOrWhiteSpace(match.PerformedBy))
            {
                return new(work, "credit", match.Name, match.PerformedBy, match.Source);
            }
            return new(work, role ? "missing-role" : "character", match.Name, Source: match.Source);
        }
        if (!role && context.Cast.FirstOrDefault(name => name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } actor)
        {
            return new(work, "actor", actor);
        }
        return new(work, "missing");
    }
}
