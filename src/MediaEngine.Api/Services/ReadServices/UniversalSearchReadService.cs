using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Application.Extras;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Security;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Display;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class UniversalSearchReadService : IUniversalSearchReadService
{
    private readonly UniversalSearchReadRepository _reads;
    private readonly CollectionCatalogReadService? catalog;
    private readonly IDatabaseConnection db;
    private readonly IDisplayProjectionReadService display;
    private readonly IHttpContextAccessor http;
    private readonly IRequestAuthorityResolver authorities;
    private readonly CharacterSpoilerService spoilers;
    private readonly IProfileRepository profiles;
    private readonly WaitingPersonalStateRepository waiting;
    private readonly IUnmatchedAssetRepository? unmatched;
    private readonly SupportingFileSearchService? supportingFiles;

    public UniversalSearchReadService(
        CollectionCatalogReadService catalog,
        IDatabaseConnection db,
        IDisplayProjectionReadService display,
        IHttpContextAccessor http,
        IRequestAuthorityResolver authorities,
        CharacterSpoilerService spoilers,
        IProfileRepository profiles,
        WaitingPersonalStateRepository waiting,
        IUnmatchedAssetRepository? unmatched = null,
        SupportingFileSearchService? supportingFiles = null)
        : this(db, display, http, authorities, spoilers, profiles, waiting, unmatched, supportingFiles)
    {
        this.catalog = catalog;
    }

    // Isolated search fixtures do not load the collection catalogue.
    internal UniversalSearchReadService(
        IDatabaseConnection db,
        IDisplayProjectionReadService display,
        IHttpContextAccessor http,
        IRequestAuthorityResolver authorities,
        CharacterSpoilerService spoilers,
        IProfileRepository profiles,
        WaitingPersonalStateRepository waiting,
        IUnmatchedAssetRepository? unmatched = null,
        SupportingFileSearchService? supportingFiles = null)
    {
        _reads = new(db);
        this.db = db;
        this.display = display;
        this.http = http;
        this.authorities = authorities;
        this.spoilers = spoilers;
        this.profiles = profiles;
        this.waiting = waiting;
        this.unmatched = unmatched;
        this.supportingFiles = supportingFiles;
    }

    public async Task<UniversalSearchResponseDto> SearchAsync(string? query, int limit, CancellationToken ct)
    {
        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length < 2)
        {
            return new UniversalSearchResponseDto(trimmed, null, [], 0);
        }

        var take = Math.Clamp(limit, 6, 80);
        var visibleWorks = await display.LoadWorksAsync(ct).ConfigureAwait(false);
        var matchingWorks = visibleWorks
            .Where(row => Matches(row, trimmed))
            .OrderByDescending(row => WorkScore(row, trimmed))
            .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .ToList();
        var allowedAssetIds = visibleWorks.Select(row => row.AssetId).Where(id => id != Guid.Empty).Distinct().ToArray();
        var allowedWorkIds = visibleWorks.Select(row => row.WorkId).Where(id => id != Guid.Empty).Distinct().ToArray();
        var authority = http.HttpContext is { } context
            ? await authorities.ResolveAsync(context, ct).ConfigureAwait(false)
            : new RequestAuthority(PrincipalKind.Anonymous, false);
        var profileId = AuthorityValidity.ValidateHuman(authority) is null
            ? authority.ActiveProfileId
            : null;
        // A paired app never gets a collection's own cover: it can show a restricted child's poster in a mixed collection and
        // /collections/{id}/artwork/poster is not a route the app door serves. The app tile is the cover of an allowed member.
        var safeCovers = authority.PrincipalKind == PrincipalKind.DelegatedUserClient
            ? visibleWorks
                .Where(row => row.WorkId != Guid.Empty && !string.IsNullOrWhiteSpace(row.CoverUrl))
                .GroupBy(row => row.WorkId)
                .ToDictionary(group => group.Key, group => group.First().CoverUrl!)
            : null;
        var peopleTask = SearchPeopleAsync(trimmed, Math.Min(8, take), allowedAssetIds, profileId, ct);
        var collectionsTask = SearchCollectionsAsync(
            trimmed, Math.Min(10, take), allowedWorkIds, profileId, safeCovers, ct);
        await Task.WhenAll(peopleTask, collectionsTask).ConfigureAwait(false);

        var results = new List<UniversalSearchResultDto>();
        results.AddRange(matchingWorks.Select(result => FromWork(result, trimmed)));
        results.AddRange(await peopleTask.ConfigureAwait(false));
        results.AddRange(await collectionsTask.ConfigureAwait(false));

        results = results
            .DistinctBy(result => $"{result.EntityType}:{result.Id}", StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(result => result.Relevance)
            .ThenBy(result => result.Title, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .ToList();

        var sections = BuildSections(results, trimmed).ToList();
        // Unmatched files are never in the results above (the display read leaves them out); they get a group of their own, found by
        // file name and embedded tags, for the same authorized profile (Library setup spec D66).
        var unmatchedMatches = await SearchUnmatchedAsync(trimmed, Math.Min(10, take), visibleWorks, ct).ConfigureAwait(false);
        if (unmatchedMatches.Count > 0)
        {
            sections.Add(new UniversalSearchSectionDto(UnmatchedKey, "Needs review", unmatchedMatches, unmatchedMatches.Count, null));
        }

        // Supporting files (documents, pictures, clips and audio kept with a title) are found by title, description and file name, and
        // follow the visibility of the title they belong to. Only a person in the Dashboard sees them: a paired app has nothing to open
        // them with. They sit after the identified results and are not counted in the response total.
        var files = await SearchSupportingFilesAsync(trimmed, authority, visibleWorks, Math.Min(10, take), ct).ConfigureAwait(false);
        if (files.Count > 0)
        {
            sections.Add(new UniversalSearchSectionDto(SupportingFilesKey, "Supporting files", files, files.Count, null));
        }

        // The profile's own items still waiting for their file after a restore: a section of its own, always last, never the top
        // result and not counted in the response total (that total is the titles the person can open).
        var fileMissing = SearchFileMissing(trimmed, authority, profileId, ct);
        if (fileMissing.Count > 0)
        {
            sections.Add(new UniversalSearchSectionDto(FileMissingKey, "File missing", fileMissing, fileMissing.Count, null));
        }

        return new UniversalSearchResponseDto(trimmed, results.FirstOrDefault(), sections, results.Count);
    }

    /// <summary>The section key of Unmatched files: found by file name and tags, listed apart from the identified results.</summary>
    public const string UnmatchedKey = "unmatched";

    // The works the profile may see whose files in a library are all Unmatched (kept or not), matched by title (the file name) and the
    // embedded tags the work already has. Authorized exactly like the normal results, and a work that also has matched files stays in them.
    private async Task<IReadOnlyList<UniversalSearchResultDto>> SearchUnmatchedAsync(
        string query,
        int limit,
        IReadOnlyList<DisplayWorkRow> identifiedWorks,
        CancellationToken ct)
    {
        if (unmatched is null)
        {
            return [];
        }

        var matching = (await display.LoadWorkLibraryRowsIncludingUnmatchedAsync(ct).ConfigureAwait(false))
            .Where(row => Matches(row, query))
            .ToList();
        if (matching.Count == 0)
        {
            return [];
        }

        var identified = identifiedWorks.Select(row => row.WorkId).ToHashSet();
        var unmatchedOnly = (await unmatched.ListWorkLibrariesAsync(matching.Select(row => row.WorkId).Distinct().ToList(), ct).ConfigureAwait(false))
            .Where(entry => entry.EveryFileUnmatched)
            .Select(entry => (entry.WorkId, entry.LibraryId))
            .ToHashSet();
        return matching
            .Where(row => !identified.Contains(row.WorkId) && unmatchedOnly.Contains((row.WorkId, (row.LibraryId ?? string.Empty).ToUpperInvariant())))
            .GroupBy(row => row.WorkId)
            .Select(group => group.First())
            .OrderByDescending(row => WorkScore(row, query))
            .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(row => FromWork(row, query))
            .ToList();
    }

    /// <summary>The section key of supporting files found by title, description and file name.</summary>
    public const string SupportingFilesKey = "supporting-files";

    private async Task<IReadOnlyList<UniversalSearchResultDto>> SearchSupportingFilesAsync(
        string query,
        RequestAuthority authority,
        IReadOnlyList<DisplayWorkRow> visibleWorks,
        int limit,
        CancellationToken ct)
    {
        if (supportingFiles is null || authority.PrincipalKind != PrincipalKind.Human)
        {
            return [];
        }

        var config = supportingFiles.Configuration;
        var matches = await supportingFiles.SearchAsync(query, visibleWorks, limit, ct).ConfigureAwait(false);
        return matches
            .Select(match =>
            {
                var extra = match.Extra;
                var owner = match.Owner;
                var mediaType = NormalizeMediaType(owner.MediaType);
                var ownerId = mediaType == "TV" && owner.RootWorkId != Guid.Empty ? owner.RootWorkId : owner.WorkId;
                var ownerName = mediaType == "TV" ? StringHelpers.FirstNonBlank(owner.ShowName, owner.Title) : owner.Title;
                var route = mediaType == "TV" && owner.RootWorkId != Guid.Empty
                    ? $"/details/tvshow/{owner.RootWorkId:D}?context=watch"
                    : WorkRoute(owner, mediaType);
                var scopeLabel = extra.EffectiveScope.Level == ExtraScopeLevel.Root ? string.Empty : extra.EffectiveScope.Label();
                var role = extra.EffectiveRole;
                var roleLabel = config.LabelFor(extra.Kind, role);
                var (_, typeLabel) = SupportingFileListService.TypeWords(extra, isFolder: false, config);
                var fileName = Path.GetFileName(extra.FilePath);
                var title = extra.DisplayTitle;
                var field = Contains(title, query) ? "title" : Contains(extra.Description, query) ? "description" : "file name";
                return new UniversalSearchResultDto(
                    extra.Id,
                    SupportingFilesKey,
                    null,
                    title,
                    string.Join(" · ", new[] { roleLabel, scopeLabel, ownerName }.Where(part => !string.IsNullOrWhiteSpace(part))),
                    null,
                    null,
                    null,
                    extra.Description,
                    route,
                    "Open",
                    MatchReason(field == "title" ? title : field == "file name" ? fileName : extra.Description, query, field),
                    Score(field == "title" ? title : field == "file name" ? fileName : extra.Description, query, field == "title" ? 0.80 : 0.66))
                {
                    Facts = [typeLabel],
                    SupportingFile = new SupportingFileSearchHitDto
                    {
                        OwnerId = ownerId,
                        OwnerName = ownerName ?? string.Empty,
                        ScopeLabel = scopeLabel,
                        Type = SupportingFileListService.TypeOf(extra, config),
                        TypeLabel = typeLabel,
                        Role = role,
                        RoleLabel = roleLabel,
                        FileName = fileName,
                    },
                };
            })
            .ToList();
    }

    /// <summary>The section key of items waiting for their file after a restore (no link, no artwork, no play).</summary>
    public const string FileMissingKey = "file-missing";

    private const int FileMissingLimit = 10;

    // A restored item whose file has not come back yet is listed by name only, for the searching profile alone. The waiting area
    // holds no View items to leak (the query takes Work, Edition and Media Asset titles only) and never a withheld (Vault) title.
    // Only a person in the Dashboard sees them: a paired app (TV web, Roku, Android) draws every section as tappable tiles and
    // these rows have nothing to open.
    private IReadOnlyList<UniversalSearchResultDto> SearchFileMissing(
        string query,
        RequestAuthority authority,
        Guid? profileId,
        CancellationToken ct)
    {
        if (authority.PrincipalKind != PrincipalKind.Human || profileId is not { } profile || profile == Guid.Empty)
        {
            return [];
        }

        var titles = waiting.SearchWaitingTitles(profile, query, FileMissingLimit, ct);
        return titles
            .Select(title =>
            {
                var year = title.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var mediaType = string.IsNullOrWhiteSpace(title.MediaType) ? null : NormalizeMediaType(title.MediaType);
                var identity = $"{title.Name}|{title.ParentName}|{year}|{mediaType}";
                return new UniversalSearchResultDto(
                    new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity))[..16]),
                    FileMissingKey,
                    mediaType,
                    title.Name,
                    string.IsNullOrWhiteSpace(title.ParentName) ? null : title.ParentName,
                    null,
                    year,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    "File missing",
                    0);
            })
            .ToList();
    }

    private async Task<IReadOnlyList<UniversalSearchResultDto>> SearchPeopleAsync(
        string query,
        int limit,
        IReadOnlyCollection<Guid> allowedAssetIds,
        Guid? profileId,
        CancellationToken ct)
    {
        if (allowedAssetIds.Count == 0)
        {
            return [];
        }

        // A character the profile has not reached neither matches the search nor is named beside an actor ("Plays ...").
        using var conn = db.CreateConnection();
        var matchedCharacterIds = UniversalSearchReadRepository.FindCharacterIdsMatching(conn, query, ct);
        var viewer = profileId is { } viewerId
            ? await profiles.GetByIdAsync(viewerId, ct).ConfigureAwait(false)
            : null;
        var hiddenCharacterIds = await spoilers.HiddenEntityIdsAsync(viewer, matchedCharacterIds, ct).ConfigureAwait(false);
        var rows = UniversalSearchReadRepository.SearchPeople(conn, query, limit, allowedAssetIds, hiddenCharacterIds, ct);

        // Two different people can share a name; each then carries a line that tells them apart (job and birth year).
        var sharedNames = rows
            .GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return rows.Select(row =>
        {
            var roles = Split(row.Roles);
            var matchedCharacters = Split(row.MatchedCharacters);
            var matchedByCharacter = matchedCharacters.Count > 0 && !Contains(row.Name, query);
            var subtitle = matchedByCharacter
                ? $"Plays {string.Join(", ", matchedCharacters.Take(2))}"
                : roles.Count > 0 ? string.Join(", ", roles.Take(3)) : row.Occupation;
            if (sharedNames.Contains(row.Name.Trim()))
            {
                subtitle = DistinguishingLine(row.Occupation, row.DateOfBirth, subtitle);
            }
            return new UniversalSearchResultDto(
                row.Id,
                "person",
                null,
                row.Name,
                subtitle,
                null,
                null,
                ArtworkVersionMarker.WithMarker($"/persons/{row.Id:D}/headshot", ArtworkVersionMarker.ForFile(row.LocalHeadshotPath)),
                row.Biography,
                $"/details/person/{row.Id:D}",
                "View Person",
                matchedByCharacter ? "Matched character portrayal" : MatchReason(row.Name, query, "person name"),
                matchedByCharacter ? Score(matchedCharacters.FirstOrDefault(), query, 0.93) : Score(row.Name, query, 0.98))
            {
                Facts = roles,
            };
        }).ToList();
    }

    private async Task<IReadOnlyList<UniversalSearchResultDto>> SearchCollectionsAsync(
        string query,
        int limit,
        IReadOnlyCollection<Guid> allowedWorkIds,
        Guid? profileId,
        IReadOnlyDictionary<Guid, string>? safeCovers,
        CancellationToken ct)
    {
        var choices = catalog is null ? null : await catalog.GetPresentationChoicesAsync(
            profileId is { } id ? await profiles.GetByIdAsync(id, ct) : null, ct);
        var rows = await _reads.SearchCollectionsAsync(query, limit, allowedWorkIds, profileId, ct, choices).ConfigureAwait(false);

        var memberCovers = safeCovers is null || rows.Count == 0
            ? new Dictionary<Guid, string>()
            : await LoadSafeCollectionCoversAsync(rows.Select(row => row.Id).ToArray(), safeCovers, ct).ConfigureAwait(false);

        return rows.Select(row =>
        {
            var entityType = CollectionEntityType(row.CollectionType);
            var isPlaylist = entityType == "playlist";
            // A root Universe with a well-formed Wikidata QID opens the Universe page, not a generic collection page.
            var universeQid = row.IsRoot == 1
                && string.Equals(row.CollectionType, "Universe", StringComparison.OrdinalIgnoreCase)
                    ? UniverseClientReadService.NormalizeQid(row.WikidataQid)
                    : null;
            var route = isPlaylist
                ? $"/listen/music/playlists/{row.Id:D}"
                : universeQid is not null
                    ? $"/universe/{universeQid}"
                    : $"/details/collection/{row.Id:D}?context=default";
            var typeLabel = isPlaylist ? "Playlist" : CollectionTypeLabel(row.CollectionType);
            return new UniversalSearchResultDto(
                row.Id,
                entityType,
                null,
                row.Name,
                $"{row.ItemCount} {(row.ItemCount == 1 ? "item" : "items")}",
                null,
                null,
                safeCovers is not null
                    ? memberCovers.GetValueOrDefault(row.Id)
                    : string.IsNullOrWhiteSpace(row.CoverArtworkPath) ? null : $"/collections/{row.Id:D}/artwork/poster",
                row.Description,
                route,
                isPlaylist ? "Open Playlist" : universeQid is not null ? "Open Universe" : entityType == "series" ? "View Series" : "Open Collection",
                MatchReason(row.Name, query, typeLabel.ToLowerInvariant()),
                Score(row.Name, query, isPlaylist ? 0.94 : 0.96))
            {
                Facts = [typeLabel, $"{row.ItemCount} owned"],
            };
        }).ToList();
    }

    // The cover of the first member the profile may see (in collection order) that has one; a collection with none gets no artwork.
    private async Task<Dictionary<Guid, string>> LoadSafeCollectionCoversAsync(
        IReadOnlyCollection<Guid> collectionIds,
        IReadOnlyDictionary<Guid, string> safeCovers,
        CancellationToken ct)
    {
        var members = await _reads.ReadCollectionMembersAsync(collectionIds, ct).ConfigureAwait(false);

        var covers = new Dictionary<Guid, string>();
        foreach (var member in members)
        {
            if (!covers.ContainsKey(member.CollectionId) && safeCovers.TryGetValue(member.WorkId, out var cover))
            {
                covers[member.CollectionId] = cover;
            }
        }

        return covers;
    }

    private static UniversalSearchResultDto FromWork(DisplayWorkRow result, string query)
    {
        var mediaType = NormalizeMediaType(result.MediaType);
        var creator = SameText(result.Author, result.Title) ? null : result.Author;
        var subtitle = FirstDifferent(result.Title, creator, result.ShowName, result.Series, result.CollectionTitle);
        var route = WorkRoute(result, mediaType);
        var matchSource = ResolveWorkMatchSource(result, query);
        var relevance = matchSource switch
        {
            "title" => Score(result.Title, query, 1.0),
            "creator" => Score(result.Author, query, 0.92),
            "series" => Score(StringHelpers.FirstNonBlank(result.Series, result.ShowName, result.CollectionTitle), query, 0.90),
            "network" => Score(StringHelpers.FirstNonBlank(result.SearchNetwork, result.Network), query, 0.78),
            "publisher" => Score(StringHelpers.FirstNonBlank(result.SearchPublisher, result.Publisher), query, 0.78),
            "country" => Score(result.CountryOfOrigin, query, 0.78),
            "franchise" => Score(result.Franchise, query, 0.78),
            _ => 0.72,
        };

        return new UniversalSearchResultDto(
            result.WorkId,
            WorkEntityType(mediaType),
            mediaType,
            result.Title,
            subtitle,
            creator,
            result.Year,
            result.CoverUrl,
            result.Description,
            route,
            PrimaryActionLabel(mediaType),
            matchSource == "country" ? "Matched country of origin" : $"Matched {matchSource}",
            relevance)
        {
            Facts = new[] { result.Rating, result.Series }
                .Where(value => !string.IsNullOrWhiteSpace(value) && !SameText(value, result.Title))
                .Cast<string>()
                .ToList(),
        };
    }

    private static IReadOnlyList<UniversalSearchSectionDto> BuildSections(
        IReadOnlyList<UniversalSearchResultDto> results,
        string query)
    {
        var definitions = new[]
        {
            new SectionDefinition("books", "Books & Comics", result => result.MediaType is "Book" or "Comic", $"/read/books?q={Uri.EscapeDataString(query)}"),
            new SectionDefinition("watch", "Movies & TV", result => result.MediaType is "Movie" or "TV", $"/watch/movies?q={Uri.EscapeDataString(query)}"),
            new SectionDefinition("music", "Music", result => result.MediaType == "Music", $"/listen/music?q={Uri.EscapeDataString(query)}"),
            new SectionDefinition("audiobooks", "Audiobooks", result => result.MediaType == "Audiobook", $"/listen/audiobooks?q={Uri.EscapeDataString(query)}"),
            new SectionDefinition("people", "People", result => result.EntityType == "person", $"/search?q={Uri.EscapeDataString(query)}&type=person"),
            new SectionDefinition("series-collections", "Series & Collections", result => result.EntityType is "series" or "collection" or "playlist", $"/search?q={Uri.EscapeDataString(query)}&type=group"),
        };

        return definitions
            .Select((definition, index) =>
            {
                var matches = results.Where(definition.Predicate).ToList();
                return new
                {
                    Definition = definition,
                    Matches = matches,
                    Index = index,
                    MaxScore = matches.Count == 0 ? 0 : matches.Max(result => result.Relevance),
                };
            })
            .Where(item => item.Matches.Count > 0)
            .OrderByDescending(item => item.MaxScore)
            .ThenBy(item => item.Index)
            .Select(item => new UniversalSearchSectionDto(
                item.Definition.Key,
                item.Definition.Title,
                item.Matches.Take(6).ToList(),
                item.Matches.Count,
                item.Definition.Key switch
                {
                    "watch" when item.Matches.All(result => result.MediaType == "TV")
                        => $"/watch/tv?q={Uri.EscapeDataString(query)}",
                    "books" when item.Matches.All(result => result.MediaType == "Comic")
                        => $"/read/comics?q={Uri.EscapeDataString(query)}",
                    _ => item.Definition.SeeAllRoute,
                }))
            .ToList();
    }

    private static string WorkRoute(DisplayWorkRow result, string mediaType) => mediaType switch
    {
        "Movie" or "TV" => $"/details/work/{result.WorkId:D}?context=watch",
        "Music" => $"/listen/music?browse=songs&track={result.WorkId:D}",
        "Audiobook" => $"/details/work/{result.WorkId:D}?context=listen",
        _ => $"/details/work/{result.WorkId:D}?context=read",
    };

    private static string NormalizeMediaType(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized.Contains("tv") || normalized.Contains("television"))
        {
            return "TV";
        }

        if (normalized.Contains("movie") || normalized.Contains("video"))
        {
            return "Movie";
        }

        if (normalized.Contains("audiobook") || normalized.Contains("m4b"))
        {
            return "Audiobook";
        }

        if (normalized.Contains("music") || normalized == "audio")
        {
            return "Music";
        }

        if (normalized.Contains("comic"))
        {
            return "Comic";
        }

        return "Book";
    }

    private static string WorkEntityType(string mediaType) => mediaType switch
    {
        "TV" => "tv-show",
        "Movie" => "movie",
        "Music" => "album",
        "Audiobook" => "audiobook",
        "Comic" => "comic",
        _ => "book",
    };

    private static string PrimaryActionLabel(string mediaType) => mediaType switch
    {
        "TV" or "Movie" => "Watch",
        "Music" => "Play",
        "Audiobook" => "Listen",
        _ => "Read",
    };

    private static string ResolveWorkMatchSource(DisplayWorkRow result, string query)
    {
        if (Contains(result.Title, query))
        {
            return "title";
        }

        if (Contains(result.Author, query))
        {
            return "creator";
        }

        if (Contains(result.Series, query) || Contains(result.ShowName, query) || Contains(result.CollectionTitle, query))
        {
            return "series";
        }

        if (Contains(result.SearchNetwork, query) || Contains(result.Network, query))
        {
            return "network";
        }

        if (Contains(result.SearchPublisher, query) || Contains(result.Publisher, query))
        {
            return "publisher";
        }

        if (Contains(result.CountryOfOrigin, query))
        {
            return "country";
        }

        if (Contains(result.Franchise, query))
        {
            return "franchise";
        }

        return "metadata";
    }

    private static bool Matches(DisplayWorkRow row, string query) =>
        Contains(row.Title, query) || Contains(row.Author, query) || Contains(row.Artist, query) ||
        Contains(row.Director, query) || Contains(row.Series, query) || Contains(row.ShowName, query) ||
        Contains(row.CollectionTitle, query) || Contains(row.Description, query) ||
        Contains(row.SearchNetwork, query) || Contains(row.Network, query)
        || Contains(row.SearchPublisher, query) || Contains(row.Publisher, query) ||
        Contains(row.CountryOfOrigin, query) || Contains(row.Franchise, query);

    private static double WorkScore(DisplayWorkRow row, string query) =>
        string.Equals(row.Title, query, StringComparison.OrdinalIgnoreCase) ? 1.0 :
        row.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0.95 :
        Contains(row.Title, query) ? 0.82 :
        Contains(row.Author, query) || Contains(row.Artist, query) || Contains(row.Director, query) ? 0.78 :
        Contains(row.Series, query) || Contains(row.ShowName, query) || Contains(row.CollectionTitle, query) ? 0.72 :
        Contains(row.SearchNetwork, query) || Contains(row.Network, query)
            || Contains(row.SearchPublisher, query) || Contains(row.Publisher, query)
            || Contains(row.CountryOfOrigin, query) || Contains(row.Franchise, query) ? 0.58 :
        0.60;

    private static string CollectionEntityType(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized.Contains("playlist") || normalized.Contains("mix"))
        {
            return "playlist";
        }

        if (normalized.Contains("series") || normalized.Contains("album") || normalized.Contains("show"))
        {
            return "series";
        }

        return "collection";
    }

    private static string CollectionTypeLabel(string? value) => string.IsNullOrWhiteSpace(value) ? "Collection" : value!;

    private static string MatchReason(string? candidate, string query, string field) =>
        string.Equals(candidate, query, StringComparison.OrdinalIgnoreCase)
            ? $"Exact {field} match"
            : candidate?.StartsWith(query, StringComparison.OrdinalIgnoreCase) == true
                ? $"{field} prefix match"
                : $"Matched {field}";

    private static double Score(string? candidate, string query, double ceiling)
    {
        if (string.Equals(candidate, query, StringComparison.OrdinalIgnoreCase))
        {
            return ceiling;
        }

        if (candidate?.StartsWith(query, StringComparison.OrdinalIgnoreCase) == true)
        {
            return Math.Max(0, ceiling - 0.05);
        }

        return Math.Max(0, ceiling - 0.18);
    }

    private static bool Contains(string? value, string query) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> Split(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    private static string? FirstDifferent(string title, params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value) && !SameText(value, title));

    private static bool SameText(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>"Actor, born 1981": what tells two people with one name apart.</summary>
    internal static string? DistinguishingLine(string? occupation, string? dateOfBirth, string? fallback)
    {
        var year = !string.IsNullOrWhiteSpace(dateOfBirth) && dateOfBirth.Trim().TrimStart('+') is { Length: >= 4 } born
            && int.TryParse(born[..4], out var parsed) ? parsed.ToString() : null;
        var job = string.IsNullOrWhiteSpace(occupation) ? null : occupation.Trim();
        return (job, year) switch
        {
            ({ } j, { } y) => $"{j}, born {y}",
            ({ } j, null) => j,
            (null, { } y) => $"Born {y}",
            _ => fallback,
        };
    }

    private sealed record SectionDefinition(
        string Key,
        string Title,
        Func<UniversalSearchResultDto, bool> Predicate,
        string SeeAllRoute);
}
