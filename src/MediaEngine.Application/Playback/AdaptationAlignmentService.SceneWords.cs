using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    internal static string LanguageCode(string? tag) => LensVocabulary.LanguageCode(tag);

    internal sealed partial class DialogueBook
    {
        private static string[] SceneWords(string[] words, string language) => LensVocabulary.SceneWords(words, language);

        private static bool SharedEvent(HashSet<string> shared, HashSet<string> dialogue, string[] passage)
        {
            var actions = shared.Count(k => k.StartsWith('@'));
            if (actions == 0 || dialogue.Any(k => k.StartsWith('@') && !shared.Contains(k)) ||
                passage.Select(Key).Any(k => k.StartsWith('@') && !shared.Contains(k)))
            {
                return false;
            }
            // Permit added narration around two matching actions, or around
            // one action with three concrete clues, including a time or place.
            var setting = shared.Overlaps(["dawn", "dusk", "midnight", "castle", "forest", "river",
                "bridge", "harbor", "station", "lighthouse"]);
            return shared.Count >= 4 && shared.Count * 3 >= dialogue.Count &&
                (actions >= 2 || setting && shared.Count(k => !k.StartsWith('@')) >= 3);
        }
    }
}
