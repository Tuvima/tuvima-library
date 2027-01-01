using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Playback;

/// <summary>Classify, never publish or discard. Recompute across authorized comparisons as the catalogue grows.</summary>
internal static class SceneEvents
{
    internal static AdaptationCandidate[] Assess(AdaptationCandidate[] scenes,
        IReadOnlyList<AdaptationCandidate[]> peers)
    {
        static bool Overlap(EditionPosition a, EditionPosition b) =>
            a.SpineIndex == b.SpineIndex && a.Start <= (b.End ?? b.Start) && b.Start <= (a.End ?? a.Start);

        return scenes.Select(scene =>
        {
            var others = peers.Select(set => set.Where(c => Overlap(scene.Book, c.Book)).MaxBy(c => c.Score))
                .OfType<AdaptationCandidate>().ToArray();
            var likely = scene.Event is not { Additional: true } && (scene.ContextAdjusted || (scene.Score >= .30 &&
                (scene.SharedWords >= 6 || scene.PhraseLength >= 7)));
            var assessment = SceneAssessment.CheckContext;
            if (scene.Screen.Start < 90000 && others.Any(c => c.Screen.Start >= 90000 && c.Book == scene.Book))
            {
                // Opening recaps often repeat dialogue from another episode.
                // Keep the evidence visible even when the excerpt scores highly.
                assessment = SceneAssessment.PossibleReference;
            }
            else if (scene.SharedWords < 5 && scene.PhraseLength < 7)
            {
                assessment = SceneAssessment.WeakEvidence;
            }
            else if (others.Length > 0)
            {
                // Prefer longer, better supported occurrences. A collision can also mean
                // different speakers reciting a formula, so retain ties for review.
                var best = others.Max(c => c.Score);
                assessment = best > scene.Score + .03 ? SceneAssessment.PossibleReference :
                    likely && scene.Score > best + .03 ? SceneAssessment.LikelyEvent : SceneAssessment.RepeatedPassage;
            }
            else if (scene.Screen.Start < 90000 && scenes.Length > 1 &&
                scenes.Skip(1).All(c => c.Book.SpineIndex < scene.Book.SpineIndex))
            {
                assessment = SceneAssessment.PossibleReference;
            }
            else if (likely)
            {
                assessment = SceneAssessment.LikelyEvent;
            }

            return scene with { Assessment = assessment, OtherScreens = others.Length };
        }).ToArray();
    }
}
