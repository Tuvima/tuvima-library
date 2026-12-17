using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain.Services;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Theming;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Services.Editing;

/// <summary>
/// What the pop-over editor knows about the item it is on: it loads the editor field snapshot the Details tool uses and turns it into the
/// field presentations (so "editable", "locked provider fact" and "inherited" mean the same everywhere). It never saves: every change is
/// staged in the pending list and written only by Save changes after Review changes.
/// </summary>
public sealed class ItemFieldEditSession
{
    private readonly IEngineApiClient _api;
    private readonly ILogger? _logger;
    private MediaEditorContextDto? _context;
    private MediaEditorScopeDto? _scope;
    private EditorSubjectDto? _subject;
    private string? _mediaType;
    private Guid? _profileId;
    private IReadOnlyDictionary<string, string>? _profileOverrides;
    private ItemEditorPreferencesResponse? _preferences;
    private MediaEditorDetailsPresentation _presentation = new();
    private bool _suggestionsLoaded;

    public ItemFieldEditSession(IEngineApiClient api, ILogger? logger = null)
    {
        _api = api;
        _logger = logger;
    }

    /// <summary>Raised whenever what the editor shows changes (a load finished or failed).</summary>
    public event Action? Changed;

    public bool Loading { get; private set; }

    public bool Loaded { get; private set; }

    public string? LoadError { get; private set; }

    /// <summary>The asset types the active scope can hold artwork for, such as CoverArt, Background and Logo.</summary>
    public IReadOnlyList<string> ArtworkSlots => _scope?.ArtworkSlots ?? [];

    public bool CanEditArtwork => _scope?.CanEditArtwork == true;

    /// <summary>For a Series of the Library: its members in order, so the Details tool can list them and open any one.</summary>
    public IReadOnlyList<EditorSubjectMemberDto> SubjectMembers => _subject?.Members ?? [];

    /// <summary>
    /// True while the editor is on a Series (a show's grouping of books, films or comics, or a Series of the Library). A Series is editable only
    /// for what is the owner's own (universal editor v8 D5): its cover, background and logo, its tags and its sort title. Its name, description,
    /// order and members come from Wikidata and its members, so they are shown locked with no way to unlock them. A member of the Series is
    /// reached from the header's dropdown and is edited as any item is.
    /// </summary>
    public bool IsSeries => EditorSeriesRules.IsSeries(SubjectKind, Header?.Kind ?? KindConfig?.Kind);

    /// <summary>For a Series of the Library (v8 D1): the Engine's reading of the header's Retail and Canonical badge; null for anything else.</summary>
    public EditorSubjectMatchBadgeDto? SubjectMatchBadge => _subject?.MatchBadge;

    /// <summary>For a Series of the Library (v8 D6): the kinds of title it holds, the choices of the header's first dropdown; empty for anything else.</summary>
    public IReadOnlyList<EditorSeriesMediaTypeDto> SeriesMediaTypes => _subject?.MediaTypes ?? [];

    /// <summary>True when the editor is on a Series of the Library (not a family root of books or films): the header's dropdowns then pick a kind of title and a title.</summary>
    public bool IsSeriesSubject => string.Equals(SubjectKind, EditorSubjectKinds.Series, StringComparison.Ordinal);

    /// <summary>The item that owns the artwork of the active scope (a season's own poster belongs to the season, not the show).</summary>
    public Guid ArtworkEntityId => _scope?.ArtworkOwnerEntityId ?? _scope?.FieldEntityId ?? Guid.Empty;

    /// <summary>What kind of item owns the artwork (Work, Person, ...).</summary>
    public string ArtworkEntityKind => _scope?.ArtworkOwnerEntityKind ?? _scope?.FieldEntityKind ?? "Work";

    /// <summary>
    /// Where the item opened sits in the Engine's own answer: show, season and episode, or album and track, outermost first, each with the id
    /// its fields are staged under (spec D7). Empty for a movie, a book, a person or any type that has no such chain.
    /// </summary>
    public IReadOnlyList<EditTrailItem> ScopeChain
    {
        get
        {
            if (_context is null || _subject is not null || SupportingFile is not null)
            {
                return [];
            }

            var tv = string.Equals(_context.MediaType, "TV", StringComparison.OrdinalIgnoreCase);
            var music = string.Equals(_context.MediaType, "Music", StringComparison.OrdinalIgnoreCase);
            var videos = VideoFolderWording.IsVideoFolderMediaType(_context.MediaType);
            return _context.Scopes
                .OrderBy(scope => scope.Order)
                .Select(scope => (Scope: scope, Kind: scope.ScopeId.ToLowerInvariant() switch
                {
                    "series" when tv => EditTrailKinds.Show,
                    "season" when tv => EditTrailKinds.Season,
                    "episode" when tv => EditTrailKinds.Episode,
                    // A folder of videos sits in the same trail as a show: Series, Section and Video take the places of Show, Season and Episode.
                    "series" when videos => EditTrailKinds.Show,
                    "section" when videos => EditTrailKinds.Season,
                    "video" when videos => EditTrailKinds.Episode,
                    "album" when music => EditTrailKinds.Album,
                    "track" when music => EditTrailKinds.Track,
                    _ => null,
                }))
                .Where(entry => entry.Kind is not null && entry.Scope.FieldEntityId != Guid.Empty)
                .Select(entry => new EditTrailItem(
                    entry.Scope.FieldEntityId,
                    string.IsNullOrWhiteSpace(entry.Scope.DisplayTitle) ? entry.Scope.Label : entry.Scope.DisplayTitle,
                    entry.Kind!))
                .ToList();
        }
    }

    /// <summary>
    /// What the editor's header shows for a library title (universal editor v5): the way around the family, the cover's colours, the file
    /// facts and the rules of the item's kind. Null for a person, Series, collection or Universe (they have no family to walk) and when the
    /// Engine could not build it; the header then draws the plain title and the tabs fall back to the kind's rules below.
    /// </summary>
    public EditorHeaderDto? Header => SupportingFile is { } file ? file.Header : _subject is null ? _context?.Header : null;

    /// <summary>
    /// The supporting file the editor is open on (universal editor v5 WP7), or null while it is on a title, person, Series or Universe. Its
    /// <see cref="Header"/> is the owner's header with the file marked current; its values and the lists the form chooses from come with it.
    /// </summary>
    public EditorSupportingFileDto? SupportingFile { get; private set; }

    /// <summary>The rules of a person, Series or Universe (tabs, facts) read from <c>config/editor.json</c>; null for a library title or when the read failed.</summary>
    public EditorHeaderConfigDto? KindConfig { get; private set; }

    /// <summary>The rules of the item being edited, from its header or, for a person, Series or Universe, from the kind's own read.</summary>
    public EditorHeaderConfigDto? Config => SupportingFile?.Config ?? Header?.Config ?? KindConfig;

    /// <summary>What the Engine reports about the active item's match (provider, provider id, Wikidata id); null when it reports nothing.</summary>
    public MediaEditorIdentitySummaryDto? Identity => _subject is null ? _scope?.IdentitySummary ?? _context?.IdentitySummary : null;

    /// <summary>The scope's own name for the item ("Season 2"), used when nothing better names its kind.</summary>
    public string ScopeLabel => _scope?.Label ?? string.Empty;

    /// <summary>The id of the active scope (movie, series, season, episode, album...), which names the kind of item being edited.</summary>
    public string ScopeId => _scope?.ScopeId ?? string.Empty;

    /// <summary>The item the editor was opened on; the provider artwork gallery is asked about this one.</summary>
    public Guid EditorEntityId { get; private set; }

    /// <summary>The media type of the item being edited (Movies, TV, Books...).</summary>
    public string MediaType => _context?.MediaType ?? _mediaType ?? string.Empty;

    /// <summary>Whether Match and Identity applies to the active scope (the editor's own rule), so the banner only offers it where it works.</summary>
    public bool CanMatch => SubjectKind == EditorSubjectKinds.Person
        ? _subject is not null && !_subject.Facts.Any(f => f.Label == "Wikidata" && !string.IsNullOrWhiteSpace(f.Value))
        :
        _subject is null && SupportingFile is null && MediaEditorMatchRule.CanMatch(_context?.MediaType ?? _mediaType, _scope?.ScopeId);

    /// <summary>
    /// The kind of thing being edited when it is a person, Series, curated collection or Universe rather than a library title (the
    /// <see cref="EditorSubjectKinds"/> value); null for a title. Its fields, pictures and tools come from the Engine's subject answer.
    /// </summary>
    public string? SubjectKind => _subject?.Kind;

    /// <summary>Whether the Artwork tool may ask the item's providers for pictures. Only a library title has providers to ask.</summary>
    public bool ProvidersAvailable => _subject is null;

    public Guid EntityId => _scope?.FieldEntityId ?? Guid.Empty;

    /// <summary>
    /// The Explicit mark of a video or a series of videos, as saved now (null for every other kind of item). Staged like any other
    /// field under <see cref="ExplicitFieldKey"/> and written by Save changes, never straight away.
    /// </summary>
    public ItemExplicitResponse? ExplicitMark { get; private set; }

    /// <summary>
    /// The Engine's totals for the Quick Facts panel (children owned of total, files, size, runtime, quality, read-only folder), or null when
    /// the read has not finished or failed; the panel then shows only what the fields say. Read-only: it is never staged or saved.
    /// </summary>
    public ItemQuickFactsDto? QuickFacts { get; private set; }

    /// <summary>The key the Explicit mark is staged under in the pending list.</summary>
    public const string ExplicitFieldKey = "explicit";

    /// <summary>Whether the active scope lets this person change its fields at all (a read-only library or file says no).</summary>
    public bool CanEditFields => _scope?.CanEditFields == true;

    // The form lock (EditorFieldLocks): which provider fields the person has unlocked to type in, per item. This is only what the form
    // shows. It is never sent to the Engine and unlocking or locking a field stages nothing; a field becomes the person's own only when
    // they change it and save.
    private readonly HashSet<string> _unlocked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the person unlocked this provider field of the active item to edit it.</summary>
    public bool IsUnlocked(string fieldKey) => _unlocked.Contains(UnlockKey(fieldKey));

    /// <summary>Unlocks one provider field of the active item so it can be typed in. Stages nothing.</summary>
    public void Unlock(string fieldKey) => _unlocked.Add(UnlockKey(fieldKey));

    /// <summary>Locks the field again (a field nobody changed). Stages nothing.</summary>
    public void Relock(string fieldKey) => _unlocked.Remove(UnlockKey(fieldKey));

    private string UnlockKey(string fieldKey) => EntityId.ToString("N") + "|" + fieldKey.Trim();

    public MediaEditorDetailsPresentation Presentation => _presentation;

    /// <summary>Existing library genres, offered while typing a genre.</summary>
    public IReadOnlyList<string> GenreSuggestions { get; private set; } = [];

    /// <summary>Existing library tags, offered while typing a tag.</summary>
    public IReadOnlyList<string> TagSuggestions { get; private set; } = [];

    /// <summary>
    /// Forgets whatever item was loaded. The editor calls this each time it opens, so a second Edit on another title never shows the
    /// first title's fields while (or instead of) loading its own.
    /// </summary>
    public void Reset()
    {
        _context = null;
        _scope = null;
        _subject = null;
        SupportingFile = null;
        _preferences = null;
        _profileOverrides = null;
        _presentation = new MediaEditorDetailsPresentation();
        _unlocked.Clear();
        ExplicitMark = null;
        QuickFacts = null;
        KindConfig = null;
        EditorEntityId = Guid.Empty;
        LoadError = null;
        Loading = false;
        Loaded = false;
        Changed?.Invoke();
    }

    /// <summary>Loads (or reloads) the editor field snapshot for the item shown on the page.</summary>
    public async Task LoadAsync(
        Guid editorEntityId,
        string? mediaType,
        string? initialScope,
        Guid? profileId,
        CancellationToken ct = default)
    {
        Loading = true;
        LoadError = null;
        _subject = null;
        SupportingFile = null;
        QuickFacts = null;
        KindConfig = null;
        Changed?.Invoke();
        try
        {
            _mediaType = mediaType;
            _profileId = profileId;
            EditorEntityId = editorEntityId;
            _context = await _api.GetMediaEditorContextAsync(editorEntityId, ct);
            if (_context is null)
            {
                LoadError = "This item's editable fields could not be loaded.";
                Loaded = false;
                return;
            }

            var scopeId = !string.IsNullOrWhiteSpace(initialScope) ? initialScope : _context.InitialScope;
            var scopes = _context.Scopes.OrderBy(scope => scope.Order).ToList();
            // The scope asked for may not exist for this kind of item (a folder of videos has Series, Section and Video where a show has
            // Show, Season and Episode). The item asked for is then the scope whose fields are staged under that very id, and only after
            // that the Engine's own choice: the editor never silently opens a parent instead of the item.
            _scope = scopes.FirstOrDefault(scope => string.Equals(scope.ScopeId, scopeId, StringComparison.OrdinalIgnoreCase))
                     ?? scopes.FirstOrDefault(scope => scope.FieldEntityId == editorEntityId)
                     ?? scopes.FirstOrDefault(scope => string.Equals(scope.ScopeId, _context.InitialScope, StringComparison.OrdinalIgnoreCase))
                     ?? scopes.FirstOrDefault();

            _preferences = null;
            _profileOverrides = null;
            if (_scope is not null && profileId is { } profile)
            {
                _preferences = await _api.GetItemEditorPreferencesAsync(_scope.FieldEntityId, profile, ct);
                _profileOverrides = ProfileOverridesFrom(_preferences);
            }

            ExplicitMark = null;
            if (_scope is not null && string.Equals(_context.MediaType, "Videos", StringComparison.OrdinalIgnoreCase))
            {
                var mark = await _api.GetItemExplicitAsync(_scope.FieldEntityId, ct);
                ExplicitMark = mark is { Supported: true } ? mark : null;
            }

            Loaded = _scope is not null;
            if (!Loaded)
            {
                LoadError = "This item has nothing editable here.";
            }

            Rebuild();
            if (_scope is not null)
            {
                await LoadQuickFactsAsync(_scope.FieldEntityId, ct);
            }

            // The library's genres and tags do not depend on the item: switching items (spec D7) reuses the lists, so it stays quick.
            if (!_suggestionsLoaded)
            {
                await LoadSuggestionsAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The page moved on while the snapshot was loading; there is nothing to show or report.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The editor could not load the fields for {EntityId}", editorEntityId);
            LoadError = "This item's editable fields could not be loaded.";
            Loaded = false;
        }
        finally
        {
            Loading = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Loads a person, Series or curated collection (universal editor spec D17) in place of a library title.</summary>
    public Task LoadSubjectAsync(Guid id, CancellationToken ct = default) =>
        LoadSubjectCoreAsync(id, token => _api.GetEditorSubjectAsync(id, token), ct);

    /// <summary>Loads a Universe, found by its Wikidata ID (spec D17a), in place of a library title.</summary>
    public Task LoadUniverseSubjectAsync(string qid, CancellationToken ct = default) =>
        LoadSubjectCoreAsync(Guid.Empty, token => _api.GetUniverseEditorSubjectAsync(qid, token), ct);

    private async Task LoadSubjectCoreAsync(Guid requestedId, Func<CancellationToken, Task<EditorSubjectDto?>> read, CancellationToken ct)
    {
        Loading = true;
        LoadError = null;
        SupportingFile = null;
        Changed?.Invoke();
        try
        {
            var subject = await read(ct);
            if (subject is null)
            {
                _subject = null;
                Loaded = false;
                LoadError = "This cannot be opened for editing right now.";
                return;
            }

            ApplySubject(subject);
            await LoadKindConfigAsync(subject.Kind, ct);
            await LoadQuickFactsAsync(subject.Id, ct);
            if (subject.Fields.Any(field => field.InputKind == EditorSubjectInputKinds.Chips))
            {
                await LoadSuggestionsAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The page moved on while the subject was loading; there is nothing to show or report.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The editor could not load {EntityId}", requestedId);
            _subject = null;
            LoadError = "This cannot be opened for editing right now.";
            Loaded = false;
        }
        finally
        {
            Loading = false;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Loads a supporting file of a title (universal editor v5 WP7) in place of the title: the Engine's one read gives its values, the
    /// roles, groups and places the form offers and the owner's header with this file marked current. Switching to the file keeps everything
    /// staged. On failure the file is not loaded and <see cref="LoadError"/> says so.
    /// </summary>
    public async Task LoadSupportingFileAsync(Guid titleId, Guid fileId, CancellationToken ct = default)
    {
        Loading = true;
        LoadError = null;
        Changed?.Invoke();
        try
        {
            var read = await _api.GetSupportingFileEditorAsync(titleId, fileId, ct);
            if (read is null)
            {
                SupportingFile = null;
                Loaded = false;
                LoadError = "This file cannot be opened for editing right now.";
                return;
            }

            ApplySupportingFile(read, fileId);
            if (!_suggestionsLoaded)
            {
                await LoadSuggestionsAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The person moved on while the file was loading; there is nothing to show or report.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The editor could not load the supporting file {FileId}", fileId);
            SupportingFile = null;
            Loaded = false;
            LoadError = "This file cannot be opened for editing right now.";
        }
        finally
        {
            Loading = false;
            Changed?.Invoke();
        }
    }

    // A supporting file has no editor scopes of its own either: a synthetic one carries what the staged editor reads from a scope (the id
    // its changes are staged under, the media type that says which library's write-back setting applies, whether it can be changed).
    private void ApplySupportingFile(EditorSupportingFileDto read, Guid fileId)
    {
        SupportingFile = read;
        _subject = null;
        QuickFacts = null;
        ExplicitMark = null;
        KindConfig = null;
        _preferences = null;
        _profileOverrides = null;
        var mediaType = read.Header?.Root.MediaType ?? string.Empty;
        _mediaType = mediaType;
        EditorEntityId = fileId;
        _context = new MediaEditorContextDto
        {
            LaunchEntityId = fileId,
            LaunchEntityKind = "SupportingFile",
            MediaType = mediaType,
            InitialScope = SupportingFileScopeId,
        };
        _scope = new MediaEditorScopeDto
        {
            ScopeId = SupportingFileScopeId,
            Label = "Supporting file",
            FieldEntityId = fileId,
            FieldEntityKind = "SupportingFile",
            ArtworkOwnerEntityId = fileId,
            ArtworkOwnerEntityKind = "SupportingFile",
            DisplayTitle = read.File.Title,
            CanEditFields = true,
            CanEditArtwork = false,
            ArtworkSlots = [],
        };
        _presentation = new MediaEditorDetailsPresentation();
        Loaded = true;
        LoadError = null;
    }

    /// <summary>The scope id a supporting file's synthetic scope carries.</summary>
    public const string SupportingFileScopeId = "supporting_file";

    // A subject has no editor scopes of its own: a synthetic one carries what the staged editor reads from a scope (the id, the
    // picture owner and slots, whether fields and pictures can be changed), and the Engine's field list becomes the presentation.
    private void ApplySubject(EditorSubjectDto subject)
    {
        _subject = subject;
        QuickFacts = null;
        ExplicitMark = null;
        _mediaType = subject.Kind;
        _preferences = null;
        _profileOverrides = null;
        EditorEntityId = subject.Id;
        _context = new MediaEditorContextDto
        {
            LaunchEntityId = subject.Id,
            LaunchEntityKind = subject.ArtworkEntityKind,
            MediaType = subject.Kind,
            InitialScope = subject.Kind,
        };
        _scope = new MediaEditorScopeDto
        {
            ScopeId = subject.Kind,
            Label = subject.Kind,
            FieldEntityId = subject.Id,
            FieldEntityKind = subject.ArtworkEntityKind,
            ArtworkOwnerEntityId = subject.Id,
            ArtworkOwnerEntityKind = subject.ArtworkEntityKind,
            DisplayTitle = subject.Title,
            CanEditFields = true,
            CanEditArtwork = subject.ArtworkSlots.Count > 0,
            ArtworkSlots = [.. subject.ArtworkSlots],
        };

        var canonicalName = subject.Kind == EditorSubjectKinds.Universe ? "canonical" : null;
        var rows = subject.Fields.Select(field => SubjectField(field, canonicalName, EditorFieldLocks.IsOwnSubjectField(subject.Kind, field.Key))).ToList();
        var facts = subject.Facts.Select(fact => new MediaEditorDetailsFieldPresentation(
            fact.Label.ToLowerInvariant().Replace(' ', '_'), string.Empty, fact.Label, fact.Value, string.Empty, "text", "Provider",
            fact.SourceLabel, null, false, false, false, 3, fact.Value, fact.Value, false)).ToList();
        var heading = rows.FirstOrDefault();
        var synopsis = rows.Skip(1).FirstOrDefault(row => row.InputKind == "textarea");
        _presentation = new MediaEditorDetailsPresentation
        {
            Heading = heading,
            Synopsis = synopsis,
            Fields = rows.Where(row => row != heading && row != synopsis).ToList(),
            Facts = facts,
        };
        Loaded = true;
        LoadError = null;
    }

    private static MediaEditorDetailsFieldPresentation SubjectField(EditorSubjectFieldDto field, string? canonicalName, bool isOwnField) => new(
        field.Key,
        field.Key,
        field.Label,
        field.Value,
        string.Empty,
        field.InputKind switch
        {
            EditorSubjectInputKinds.TextArea => "textarea",
            EditorSubjectInputKinds.Choice => "choice",
            _ => "text",
        },
        field.IsOverridden ? "Override" : "Canonical",
        field.SourceLabel,
        null,
        true,
        field.IsOverridden,
        field.InputKind == EditorSubjectInputKinds.Chips,
        1,
        field.Value,
        field.Value,
        false,
        CanonicalName: canonicalName,
        Options: field.InputKind == EditorSubjectInputKinds.Choice
            ? field.Options.Select(option => new MediaEditorChoiceOption(option.Value, option.Label)).ToList()
            : null,
        IsOwnField: isOwnField,
        ProviderValue: field.IsOverridden && !string.IsNullOrWhiteSpace(field.CanonicalValue) ? field.CanonicalValue : null);

    // A person, Series or Universe has no header of its own, so its tabs and facts come from the kind's rules in config/editor.json. A kind the
    // file does not know (a curated collection) or a failed read leaves the editor on its standard tabs.
    private async Task LoadKindConfigAsync(string kind, CancellationToken ct)
    {
        KindConfig = null;
        if (!EditorKindNames.All.Contains(kind, StringComparer.Ordinal))
        {
            return;
        }

        try
        {
            KindConfig = await _api.GetEditorKindConfigAsync(kind, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogDebug(ex, "The editor's rules for {Kind} were unavailable", kind);
            KindConfig = null;
        }
    }

    // The totals only add to the panel: a failed or missing read leaves the facts the fields give, and never blocks the editor.
    private async Task LoadQuickFactsAsync(Guid id, CancellationToken ct)
    {
        try
        {
            QuickFacts = id == Guid.Empty ? null : await _api.GetEditorQuickFactsAsync(id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogDebug(ex, "The editor's Quick Facts totals were unavailable for {EntityId}", id);
            QuickFacts = null;
        }
    }

    private async Task LoadSuggestionsAsync(CancellationToken ct)
    {
        try
        {
            var genres = _api.GetItemEditorSuggestionsAsync("genre", null, ct);
            var tags = _api.GetItemEditorSuggestionsAsync("tags", null, ct);
            await Task.WhenAll(genres, tags);
            GenreSuggestions = genres.Result;
            TagSuggestions = tags.Result;
            _suggestionsLoaded = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Suggestions only help typing; the fields work without them.
            _logger?.LogDebug(ex, "Editor suggestions were unavailable");
            GenreSuggestions = [];
            TagSuggestions = [];
        }
    }

    /// <summary>Finds the first of the given keys that the active scope presents (editable or not).</summary>
    public MediaEditorDetailsFieldPresentation? Find(params string[] keys)
    {
        foreach (var key in keys)
        {
            var field = AllFields().FirstOrDefault(candidate => string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase));
            if (field is not null)
            {
                return field;
            }
        }

        return null;
    }

    /// <summary>All presented fields once each: heading, synopsis, then the editor's primary and additional fields.</summary>
    public IReadOnlyList<MediaEditorDetailsFieldPresentation> AllFields() => EnumerateFields().ToList();

    /// <summary>
    /// What the Match tool starts from: the item, the kind of record it is looked up as and the details it holds now. Null until the
    /// fields have loaded.
    /// </summary>
    public EditorMatchSubject? MatchSubject()
    {
        if (!Loaded || _scope is null)
        {
            return null;
        }

        var rows = AllFields();
        string? Pick(params string[] keys) => keys
            .Select(key => Find(key))
            .Select(field => field?.DisplayValue ?? field?.Value)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        var draft = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var value = row.RawValue ?? row.Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                draft[row.Key] = value;
            }
        }

        var overridden = rows
            .Where(row => row.CanRevert)
            .Select(row => string.IsNullOrWhiteSpace(row.OverrideKey) ? row.Key : row.OverrideKey)
            .ToList();
        var mediaType = ReviewTargetResolver.NormalizeMediaType(_context?.MediaType ?? _mediaType) switch
        {
            "Movie" => "Movies",
            "Audiobook" => "Audiobooks",
            var other => other,
        };
        var group = string.IsNullOrWhiteSpace(_scope.CanonicalTargetGroup) ? _scope.ScopeId : _scope.CanonicalTargetGroup;
        var title = Pick("title") ?? _scope.DisplayTitle;
        return new EditorMatchSubject(
            _scope.FieldEntityId,
            mediaType,
            _scope.ScopeId,
            group,
            title,
            Pick("artist", "author", "director", "creator"),
            Pick("album", "show_name", "series"),
            Pick("year", "original_release_year", "release_year", "publication_year"),
            draft,
            overridden);
    }

    /// <summary>The empty Tags row the editor offers when no tags exist yet and tags can be added.</summary>
    public MediaEditorDetailsFieldPresentation? EmptyTagsField => _presentation.CanAddTags
        ? new MediaEditorDetailsFieldPresentation(
            "custom_tags", "custom_tags", "Tags", string.Empty, "Label", "text", "Override", "Library override", null,
            true, false, true, 2, string.Empty, string.Empty, false, IsOwnField: true)
        : null;

    private IEnumerable<MediaEditorDetailsFieldPresentation> EnumerateFields()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<MediaEditorDetailsFieldPresentation?> { _presentation.Heading, _presentation.Synopsis };
        ordered.AddRange(_presentation.Fields);
        ordered.AddRange(_presentation.AdditionalFields);
        ordered.AddRange(_presentation.Facts);
        foreach (var field in ordered)
        {
            if (field is not null && seen.Add(field.Key))
            {
                yield return field;
            }
        }
    }

    private void Rebuild()
    {
        if (SupportingFile is not null)
        {
            // A supporting file has its own form; there are no provider fields to present.
            return;
        }

        if (_subject is not null)
        {
            // A subject's presentation comes whole from the Engine's answer; there is no scope snapshot to rebuild it from.
            return;
        }

        if (_scope is null || _context is null)
        {
            _presentation = new();
            return;
        }

        var scopes = _context.Scopes.ToDictionary(scope => scope.ScopeId, StringComparer.OrdinalIgnoreCase);
        var mediaType = !string.IsNullOrWhiteSpace(_context.MediaType) ? _context.MediaType : _mediaType;
        _presentation = MediaEditorDetailsPresenter.Build(_scope, scopes, mediaType, draft: null, _profileOverrides);
    }

    private static IReadOnlyDictionary<string, string>? ProfileOverridesFrom(ItemEditorPreferencesResponse? preferences) =>
        preferences?.DisplayOverrides
            .Where(pair => !MediaEditorTagRules.IsLibraryTagsKey(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
}
