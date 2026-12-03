namespace MediaEngine.Storage.Backup;

/// <summary>
/// The kinds of structural fix a backup keeps (backup and restore spec D21). Each is a person's own choice that a rescan
/// cannot work out again, kept against the exact file it was made for.
/// </summary>
public enum KeptFixKind
{
    /// <summary>A locked or rejected match: the target the person chose, and the ids they said are wrong.</summary>
    Match,

    /// <summary>A locked Series placement: the Series the person picked (or none, when they chose "not in a Series").</summary>
    SeriesPlacement,

    /// <summary>Which episodes a file covers: each episode by show and numbers, with its place in the file.</summary>
    EpisodeCoverage,

    /// <summary>An edition moved to another title: the title it was moved to.</summary>
    EditionMove,

    /// <summary>
    /// A locked or rejected match on a show or an album (spec D27, D28). A parent has no file of its own, so it is kept by a few of the files
    /// under it: whichever of them is identified first brings the lock back to the show or album that file belongs to.
    /// </summary>
    ParentMatch,
}

/// <summary>
/// A title named by canonical id and never by a catalogue row id, so it can be found again after a rescan. The
/// <see cref="Ids"/> are the title's own external ids (Wikidata id first, then others). A title that is an episode or a
/// track is also named by its parent's ids and its numbers.
/// </summary>
/// <param name="Ids">External ids, id type (lower case) to value. <c>wikidata_qid</c> is the one to try first.</param>
/// <param name="ParentIds">The ids of the title's top parent (a show, an album), when it has one.</param>
/// <param name="ParentOrdinal">The position of the title's own parent when that is not the top (a season number).</param>
/// <param name="Ordinal">The title's own position (an episode or track number).</param>
public sealed record KeptFixTarget(
    IReadOnlyDictionary<string, string> Ids,
    IReadOnlyDictionary<string, string> ParentIds,
    int? ParentOrdinal,
    int? Ordinal)
{
    /// <summary>The id type that is tried before any other.</summary>
    public const string WikidataIdType = "wikidata_qid";

    /// <summary>
    /// True when the title can be recognised again: it has an id of its own, or a parent with ids and its own number.
    /// A title with neither cannot be named without a catalogue row id, so no fix is kept for it.
    /// </summary>
    public bool IsNamed => Ids.Count > 0 || (ParentIds.Count > 0 && Ordinal is not null);

    /// <summary>A target that has only ids of its own.</summary>
    public static KeptFixTarget FromIds(IReadOnlyDictionary<string, string> ids) =>
        new(ids, new Dictionary<string, string>(), null, null);
}

/// <summary>One episode a file covers, with where it sits in the file.</summary>
/// <param name="Episode">The episode, named by show and numbers.</param>
/// <param name="Position">The episode's place in the file, starting at 1.</param>
/// <param name="StartSeconds">Where it starts in the file, when known.</param>
/// <param name="EndSeconds">Where it ends in the file, when known.</param>
public sealed record KeptFixCoverage(KeptFixTarget Episode, int Position, double? StartSeconds, double? EndSeconds);

/// <summary>
/// One kept fix: a file's fingerprint (the SHA-256 of the file, lower-case hex, as in <c>media_assets.content_hash</c>) and what
/// the person fixed about it. A file can have one fix of each kind. A file whose fingerprint changed matches no fix (D22).
/// </summary>
/// <param name="Fingerprint">The file's fingerprint.</param>
/// <param name="Kind">What was fixed.</param>
/// <param name="Target">
/// The match the person locked (<see cref="KeptFixKind.Match"/>; no ids means they locked "no match"), the Series (<see cref="KeptFixKind.SeriesPlacement"/>;
/// null means they chose "not in a Series") or the title the edition was moved to (<see cref="KeptFixKind.EditionMove"/>). Null for episode coverage.
/// </param>
/// <param name="Locked">For a match fix: true when the person locked the match (false when they only rejected ids).</param>
/// <param name="MatchSource">For a match fix: who set the match, as the Library recorded it.</param>
/// <param name="RejectedQids">For a match fix: the Wikidata ids the person said are not this title.</param>
/// <param name="Covers">For an episode coverage fix: every episode the file covers, in file order.</param>
/// <remarks>
/// A <see cref="KeptFixKind.ParentMatch"/> fix is pinned to the files under the show or album instead: <see cref="Fingerprint"/> is the first of
/// them and <see cref="ChildFingerprints"/> lists all of them (at most <see cref="MaxChildFiles"/>, the first included).
/// </remarks>
public sealed record KeptFix(
    string Fingerprint,
    KeptFixKind Kind,
    KeptFixTarget? Target,
    bool Locked,
    string? MatchSource,
    IReadOnlyList<string> RejectedQids,
    IReadOnlyList<KeptFixCoverage> Covers)
{
    /// <summary>The most files a show or album fix is pinned to (D27): the first, the middle, the last and two spread between.</summary>
    public const int MaxChildFiles = 5;

    /// <summary>For a show or album fix: the fingerprints of the files it is kept by, <see cref="Fingerprint"/> first. Empty for every other kind.</summary>
    public IReadOnlyList<string> ChildFingerprints { get; init; } = [];

    /// <summary>A locked or rejected match.</summary>
    public static KeptFix ForMatch(string fingerprint, KeptFixTarget target, bool locked, string? matchSource, IReadOnlyList<string> rejectedQids) =>
        new(fingerprint, KeptFixKind.Match, target, locked, matchSource, rejectedQids, []);

    /// <summary>A locked Series placement; <paramref name="series"/> is null for "not in a Series".</summary>
    public static KeptFix ForSeriesPlacement(string fingerprint, KeptFixTarget? series) =>
        new(fingerprint, KeptFixKind.SeriesPlacement, series, false, null, [], []);

    /// <summary>The episodes a file covers.</summary>
    public static KeptFix ForEpisodeCoverage(string fingerprint, IReadOnlyList<KeptFixCoverage> covers) =>
        new(fingerprint, KeptFixKind.EpisodeCoverage, null, false, null, [], covers);

    /// <summary>An edition moved to another title.</summary>
    public static KeptFix ForEditionMove(string fingerprint, KeptFixTarget target) =>
        new(fingerprint, KeptFixKind.EditionMove, target, false, null, [], []);

    /// <summary>
    /// A locked or rejected match on a show or album, kept by the files under it. <paramref name="childFingerprints"/> are sorted and de-duplicated;
    /// the first becomes the fix's own <see cref="Fingerprint"/>.
    /// </summary>
    public static KeptFix ForParentMatch(KeptFixTarget target, bool locked, IReadOnlyList<string> rejectedQids, IEnumerable<string> childFingerprints)
    {
        var children = childFingerprints.Distinct(StringComparer.Ordinal).OrderBy(hash => hash, StringComparer.Ordinal).Take(MaxChildFiles).ToList();
        return new KeptFix(children[0], KeptFixKind.ParentMatch, target, locked, null, rejectedQids, []) { ChildFingerprints = children };
    }
}
