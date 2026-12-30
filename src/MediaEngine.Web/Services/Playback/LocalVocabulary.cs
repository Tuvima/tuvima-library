using MediaEngine.Contracts.Reading;

namespace MediaEngine.Web.Services.Playback;

/// <summary>Small built-in media glossary. A profile can add its own definitions in Notebook.</summary>
internal static class LocalVocabulary
{
    private static readonly Dictionary<string, string> Glossary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abridged"] = "Shortened by leaving out some of the original material.",
        ["adaptation"] = "A work retold in a different form, such as a film based on a novel.",
        ["allegory"] = "A story whose characters or events also represent a wider idea.",
        ["alliteration"] = "The repetition of an initial consonant sound in nearby words.",
        ["allusion"] = "An indirect reference to a person, event or another work.",
        ["antagonist"] = "A character or force that opposes the main character.",
        ["anthology"] = "A collection of separate works brought together in one volume or series.",
        ["canon"] = "The works or events treated as part of an established story.",
        ["cliffhanger"] = "An ending that leaves a central question or danger unresolved.",
        ["denouement"] = "The part of a story in which its remaining complications are resolved.",
        ["diegetic"] = "Part of the story world, such as music the characters can hear.",
        ["epigraph"] = "A short quotation at the beginning of a work or section.",
        ["epilogue"] = "A closing section that follows the main events of a story.",
        ["foreshadowing"] = "An earlier detail that hints at something still to come.",
        ["imprint"] = "A publishing name under which a publisher releases books.",
        ["metaphor"] = "A figure of speech that describes one thing in terms of another.",
        ["montage"] = "A sequence of edited shots that presents a pattern or passage of time.",
        ["motif"] = "A recurring detail, image, phrase or musical idea.",
        ["narrator"] = "The voice or character telling a story.",
        ["novella"] = "A prose narrative usually longer than a short story and shorter than a novel.",
        ["overture"] = "An instrumental introduction to a larger work.",
        ["prequel"] = "A later work set before the events of an earlier one.",
        ["prologue"] = "An introductory section that sets up the main story.",
        ["protagonist"] = "The central character whose actions or experience drive a story.",
        ["refrain"] = "A line or group of lines repeated in a poem or song.",
        ["simile"] = "A comparison made explicitly with a word such as like or as.",
        ["unabridged"] = "Presented in full, without shortening the original text."
    };

    internal static string? Definition(string word, string language, IEnumerable<NotebookItem> entries)
    {
        var personal = entries.FirstOrDefault(e => e.Original.Source == "Vocabulary" &&
            string.Equals(e.Original.Label, word.Trim(), StringComparison.OrdinalIgnoreCase) &&
            e.Details.Tags?.Contains(language) == true && !string.IsNullOrWhiteSpace(e.Details.Note));
        return personal?.Details.Note ?? (language == "en" ? Glossary.GetValueOrDefault(word.Trim()) : null);
    }

    internal static async Task<Dictionary<string, string>> LookupAsync(TextReader input, IEnumerable<string> selected,
        CancellationToken ct)
    {
        var terms = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (await input.ReadLineAsync(ct) is { } line)
        {
            ct.ThrowIfCancellationRequested();
            var split = line.IndexOf('\t');
            if (split is < 1 or > 100 || line.Length > 4101)
            {
                continue;
            }

            var word = line[..split].Trim();
            var meaning = line[(split + 1)..].Trim();
            if (terms.Contains(word) && meaning.Length is > 0 and <= 4000)
            {
                definitions.TryAdd(word, meaning);
            }
        }
        return definitions;
    }

    internal static NotebookSave Save(string word, string definition, string language, string collection,
        string hash, NotebookPosition position, Guid key) =>
        new("lens", position, Label: word.Trim(), Source: "Vocabulary", ExternalId: key.ToString("D"),
            ContentHash: hash, Details: new(Note: definition.Trim(), Tags: [language], Collections: [collection]));
}
