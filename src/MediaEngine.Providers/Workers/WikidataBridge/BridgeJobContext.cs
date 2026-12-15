using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>
/// Per-job working state accumulated across phases 2–5, consumed in phase 6 (health pass WP20: lifted out of the matcher so every part shares it).
/// </summary>
internal sealed class BridgeJobContext
{
    private string _step = "starting";

    public IdentityJob Job { get; }
    public Exception? LookupFailure { get; set; }

    /// <summary>What finishing this job is doing now, so a job that stops moving can be named in the log (speed: #1360).</summary>
    public string Step
    {
        get => Volatile.Read(ref _step);
        set => Volatile.Write(ref _step, value);
    }

    public MediaType MediaType { get; }
    public IReadOnlyList<BridgeIdEntry> BridgeIds { get; }
    public Dictionary<string, string> BridgeDict { get; }
    public Dictionary<string, string> WikidataProps { get; }
    public string? TitleHint { get; }
    public string? AuthorHint { get; }
    public string? YearHint { get; }
    public string? AlbumHint { get; }
    public string? ArtistHint { get; }
    public string? SeriesHint { get; }
    public bool BookSourceConflict { get; set; }
    public string? ComicVolume { get; init; }
    public string? ComicWriter { get; init; }
    public string? ComicPublisher { get; init; }
    public string? ComicStartYear { get; init; }
    public string? SeriesPosition { get; init; }
    public string? FileIsbn { get; init; }
    public string? NarratorHint { get; init; }
    public string? LanguageHint { get; }
    public int? SeasonNumber { get; }
    public int? EpisodeNumber { get; }
    public string? IssueNumber { get; }

    // Populated during Phase 5 distribution.
    public string? ResolvedQid { get; set; }
    public string? MatchedBy { get; set; }
    public string? PrimaryBridgeIdType { get; set; }
    public List<ProviderClaim> AdditionalClaims { get; } = [];
    public IReadOnlyDictionary<string, string>? CollectedBridgeIds { get; set; }
    public MediaOperation? Operation { get; set; }

    // What a person decided about this item's Wikidata link (universal editor v5): items never to align to, and no lookup at all after a removal.
    public IReadOnlySet<string> RejectedQids { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public bool LookupSkipped { get; set; }

    // Populated during Phase 6 QID dedup (E1). When set, FinaliseJobAsync uses
    // these claims instead of calling FetchAsync again for this job.
    public IReadOnlyList<ProviderClaim>? PreFetchedClaims { get; set; }

    public BridgeJobContext(
        IdentityJob Job,
        MediaType MediaType,
        IReadOnlyList<BridgeIdEntry> BridgeIds,
        Dictionary<string, string> BridgeDict,
        Dictionary<string, string> WikidataProps,
        string? TitleHint,
        string? AuthorHint,
        string? YearHint,
        string? AlbumHint,
        string? ArtistHint,
        string? SeriesHint,
        string? LanguageHint,
        int? SeasonNumber,
        int? EpisodeNumber,
        string? IssueNumber)
    {
        this.Job = Job;
        this.MediaType = MediaType;
        this.BridgeIds = BridgeIds;
        this.BridgeDict = BridgeDict;
        this.WikidataProps = WikidataProps;
        this.TitleHint = TitleHint;
        this.AuthorHint = AuthorHint;
        this.YearHint = YearHint;
        this.AlbumHint = AlbumHint;
        this.ArtistHint = ArtistHint;
        this.SeriesHint = SeriesHint;
        this.LanguageHint = LanguageHint;
        this.SeasonNumber = SeasonNumber;
        this.EpisodeNumber = EpisodeNumber;
        this.IssueNumber = IssueNumber;
    }
}
