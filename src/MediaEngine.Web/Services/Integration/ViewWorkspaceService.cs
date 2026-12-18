using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;

namespace MediaEngine.Web.Services.Integration;

public sealed class ViewWorkspaceService(IEngineApiClient api)
{
    private bool _initialized;
    private bool _galleriesLoaded;
    private int _galleryRequest;
    public event Action? GalleriesChanged;
    private Task? _initializing;
    private int _generation;
    private TaskCompletionSource _ready = NewReady();

    private static TaskCompletionSource NewReady() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ViewScopeResolutionDto? Scopes { get; private set; }
    public ViewPreferencesDto? Preferences { get; private set; }
    /// <summary>Other households a server administrator can open (read-only); empty for everyone else.</summary>
    public ViewOtherPeopleDto? OtherPeople { get; private set; }
    public ViewScopeKind ScopeKind => Scopes?.Scope.Kind ?? Preferences?.Scope ?? ViewScopeKind.Shared;
    // A resolved Mine scope carries the owner profile as response context, but
    // scopeProfileId is a request discriminator only for explicit Profile scope.
    public Guid? ScopeProfileId => ScopeKind.CarriesProfileId()
        ? Scopes?.Scope.ProfileId ?? Preferences?.ScopeProfileId
        : null;
    /// <summary>True when <paramref name="profileId"/> is a person in another household (browsed read-only through "Other people").</summary>
    public bool IsOtherPerson(Guid? profileId) => OtherPersonName(profileId) is not null;

    public string? OtherPersonName(Guid? profileId) => profileId is { } id
        ? OtherPeople?.Households.SelectMany(household => household.People).FirstOrDefault(person => person.ProfileId == id)?.DisplayName
        : null;

    // Until the scopes load the answer is unknown, so nothing is hidden; once they do, a kind the profile may not use is not offered (the Engine already withholds its items).
    public bool CanViewDocuments => Scopes?.CanViewDocuments != false;
    public bool CanViewPersonalVideos => Scopes?.CanViewPersonalVideos != false;
    /// <summary>The Photos entry is the timeline of photos and personal videos together, so it shows while the profile may use either.</summary>
    public bool CanViewPhotoTimeline => Scopes is null || Scopes.CanViewPhotos || Scopes.CanViewPersonalVideos;

    public ViewTimelineDensity Density => Preferences?.TimelineDensity ?? ViewTimelineDensity.Comfortable;
    public bool ViewerInfoOpen => Preferences?.ViewerInfoOpen ?? true;
    public IReadOnlyList<ViewGalleryDto> OwnedGalleries { get; private set; } = [];
    public IReadOnlyList<ViewGalleryDto> SharedGalleries { get; private set; } = [];
    // The gallery index and both rails exclude saved document searches. Documents still reads the full set.
    public IReadOnlyList<ViewGalleryDto> OwnedGalleryLinks { get; private set; } = [];
    public IReadOnlyList<ViewGalleryDto> SharedGalleryLinks { get; private set; } = [];

    private static bool IsGallery(ViewGalleryDto gallery) =>
        gallery.Kind != ViewGalleryKind.Smart || !ViewSmartGalleryRules.IsDocumentView(gallery.SmartRuleJson);

    public IReadOnlyList<Guid> PendingNewGalleryItems { get; private set; } = [];

    /// <summary>How many of the person's own documents wait in the Inbox; the Documents tab shows it when above zero.</summary>
    public int DocumentInboxCount { get; private set; }

    /// <summary>Raised when <see cref="DocumentInboxCount"/> changes so the View shell can redraw its badge.</summary>
    public event Action? DocumentInboxChanged;

    /// <summary>Raised after the Viewing switch changes whose library View shows, so every View page reloads together.</summary>
    public event Func<Task>? ScopeChanged;

    /// <summary>
    /// Loads the person's own Inbox count (never another scope's). Nothing is asked when the profile may not see
    /// Documents. When the Engine cannot answer, the client has already logged it and the last count stays.
    /// </summary>
    public async Task RefreshDocumentInboxAsync(CancellationToken ct = default)
    {
        if (Scopes?.CanViewDocuments == false)
        {
            SetDocumentInboxCount(0);
            return;
        }

        var summary = await api.GetViewDocumentInboxSummaryAsync(ViewScopeKind.Mine, null, ct);
        if (summary is not null)
        {
            SetDocumentInboxCount(Math.Max(0, summary.Count));
        }
    }

    /// <summary>Groups of faces waiting for a name, shown as a count on People. Zero when face recognition is off.</summary>
    public int PeopleWaitingCount { get; private set; }

    public event Action? PeopleWaitingChanged;

    public async Task RefreshPeopleWaitingAsync(CancellationToken ct = default)
    {
        var progress = await api.GetViewFaceProgressAsync(ct);
        var count = progress is null || progress.State == ViewFaceStates.Off ? 0 : Math.Max(0, progress.UnnamedGroups);
        if (count == PeopleWaitingCount)
        {
            return;
        }

        PeopleWaitingCount = count;
        PeopleWaitingChanged?.Invoke();
    }

    private void SetDocumentInboxCount(int count)
    {
        if (DocumentInboxCount == count)
        {
            return;
        }

        DocumentInboxCount = count;
        DocumentInboxChanged?.Invoke();
    }

    public void Reset()
    {
        DocumentInboxCount = 0;
        _initialized = false;
        _initializing = null;
        _generation++;
        _ready = NewReady();
        _galleriesLoaded = false;
        Scopes = null;
        Preferences = null;
        OtherPeople = null;
        OwnedGalleries = [];
        SharedGalleries = [];
        OwnedGalleryLinks = [];
        SharedGalleryLinks = [];
        PendingNewGalleryItems = [];
        _trashFailures = [];
    }

    /// <summary>
    /// Loads the View settings (preferences, scopes, other people) once. Callers that arrive while the load is
    /// running share it instead of asking the Engine again. The View shell owns this call; a page inside the shell
    /// waits for <see cref="WhenReadyAsync"/> instead of starting its own.
    /// </summary>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized)
        {
            return Task.CompletedTask;
        }

        if (_initializing is { } running)
        {
            return running;
        }

        var load = LoadAsync(_ready, _generation, ct);
        // A load that already ended (even by failing) is not kept, so the next call tries again.
        if (!load.IsCompleted)
        {
            _initializing = load;
        }

        return load;
    }

    /// <summary>
    /// Completes when the View settings have been loaded by <see cref="InitializeAsync"/>, whether or not the load
    /// found anything, so a page can wait for the shell without asking the Engine itself.
    /// </summary>
    public Task WhenReadyAsync() => _initialized ? Task.CompletedTask : _ready.Task;

    private async Task LoadAsync(TaskCompletionSource ready, int generation, CancellationToken ct)
    {
        try
        {
            var preferencesTask = api.GetViewPreferencesAsync(ct);
            var scopesTask = api.GetViewScopesAsync(ct: ct);
            await Task.WhenAll(preferencesTask, scopesTask);
            var preferences = await preferencesTask;
            var scopes = await scopesTask;
            var otherPeople = scopes?.CanBrowseOtherPeople == true ? await api.GetViewOtherPeopleAsync(ct) : null;
            // Settings that arrive after a reset (a different profile) belong to nobody now.
            if (generation == _generation)
            {
                Preferences = preferences;
                Scopes = scopes;
                OtherPeople = otherPeople;
                _initialized = true;
            }
        }
        finally
        {
            // A failed or cancelled load must not leave a waiting page spinning forever, and the next call may retry.
            if (generation == _generation)
            {
                _initializing = null;
            }

            ready.TrySetResult();
        }
    }

    public async Task<bool> SelectScopeAsync(ViewScopeKind kind, Guid? profileId, CancellationToken ct = default)
    {
        profileId = kind.CarriesProfileId() ? profileId : null;
        var saved = await api.UpdateViewPreferencesAsync(kind, profileId, Density, ViewerInfoOpen, ct);
        if (saved is null)
        {
            return false;
        }

        Preferences = saved;
        Scopes = await api.GetViewScopesAsync(kind, profileId, ct);
        if (Scopes is null)
        {
            return false;
        }

        await LoadGalleriesAsync(force: true, ct);
        if (ScopeChanged is { } handlers)
        {
            foreach (var handler in handlers.GetInvocationList().Cast<Func<Task>>())
            {
                await handler();
            }
        }

        return true;
    }

    /// <summary>Selects a scope from its "Kind:profileId" switch value.</summary>
    public Task<bool> SelectScopeValueAsync(string? value, CancellationToken ct = default)
    {
        var parts = value?.Split(':', 2) ?? [];
        if (parts.Length == 0 || !Enum.TryParse<ViewScopeKind>(parts[0], true, out var kind))
        {
            return Task.FromResult(false);
        }

        Guid? profile = parts.Length == 2 && Guid.TryParse(parts[1], out var parsed) ? parsed : null;
        return SelectScopeAsync(kind, profile, ct);
    }

    public async Task<bool> SetDensityAsync(ViewTimelineDensity density, CancellationToken ct = default)
    {
        var saved = await api.UpdateViewPreferencesAsync(ScopeKind, ScopeProfileId, density, ViewerInfoOpen, ct);
        if (saved is null)
        {
            return false;
        }

        Preferences = saved;
        return true;
    }

    private bool _mapLoaded;

    /// <summary>True when this person chose the built-in map only (no online map tiles). Read once, then kept; call <see cref="EnsureMapPreferenceAsync"/> first.</summary>
    public bool BuiltInMapOnly { get; private set; }

    public async Task EnsureMapPreferenceAsync(CancellationToken ct = default)
    {
        if (_mapLoaded)
        {
            return;
        }
        BuiltInMapOnly = await api.GetViewMapBuiltInOnlyAsync(ct);
        _mapLoaded = true;
    }

    /// <summary>True when this person switched on reading the words inside their own photos. Loaded with the page; changed with <see cref="SetReadWordsInPhotosAsync"/>.</summary>
    public bool ReadWordsInPhotos { get; private set; }

    public async Task RefreshReadWordsInPhotosAsync(CancellationToken ct = default) =>
        ReadWordsInPhotos = await api.GetViewReadWordsInPhotosAsync(ct);

    public async Task<bool> SetReadWordsInPhotosAsync(bool readWords, CancellationToken ct = default)
    {
        if (!await api.SetViewReadWordsInPhotosAsync(readWords, ct))
        {
            return false;
        }

        ReadWordsInPhotos = readWords;
        return true;
    }

    public async Task<bool> SetBuiltInMapOnlyAsync(bool builtInOnly, CancellationToken ct = default)
    {
        if (!await api.SetViewMapBuiltInOnlyAsync(builtInOnly, ct))
        {
            return false;
        }
        BuiltInMapOnly = builtInOnly;
        _mapLoaded = true;
        return true;
    }

    public async Task<bool> SetViewerInfoOpenAsync(bool open, CancellationToken ct = default)
    {
        if (Preferences is not null)
        {
            Preferences = Preferences with { ViewerInfoOpen = open };
        }
        var saved = await api.UpdateViewPreferencesAsync(ScopeKind, ScopeProfileId, Density, open, ct);
        if (saved is null)
        {
            return false;
        }
        Preferences = saved;
        return true;
    }

    public async Task LoadGalleriesAsync(bool force = false, CancellationToken ct = default)
    {
        if (_galleriesLoaded && !force)
        {
            return;
        }

        var generation = _generation;
        var request = ++_galleryRequest;
        var result = await api.GetViewGalleriesAsync(ct);
        if (generation != _generation || request != _galleryRequest)
        {
            return;
        }

        OwnedGalleries = result?.Owned.OrderBy(gallery => gallery.SortOrder).ThenBy(gallery => gallery.Name, StringComparer.OrdinalIgnoreCase).ThenBy(gallery => gallery.Id).ToList() ?? [];
        SharedGalleries = result?.SharedWithYou.OrderBy(gallery => gallery.Name).ToList() ?? [];
        OwnedGalleryLinks = OwnedGalleries.Where(IsGallery).ToList();
        SharedGalleryLinks = SharedGalleries.Where(IsGallery).ToList();
        _galleriesLoaded = result is not null;
        GalleriesChanged?.Invoke();
    }

    public void StageNewGalleryItems(IReadOnlyCollection<Guid> itemIds) => PendingNewGalleryItems = [.. itemIds.Distinct()];

    private Dictionary<Guid, string> _trashFailures = [];

    /// <summary>
    /// Why an item stayed in Trash the last time the person emptied it ("the file is in use"), for the note on its tile. Kept for the
    /// session only: it is page state, never stored. Null when the item has no note.
    /// </summary>
    public string? TrashFailureReason(Guid itemId) => _trashFailures.GetValueOrDefault(itemId);

    /// <summary>Replaces the notes with what the latest Empty Trash reported; an item that went, or is no longer listed, loses its note.</summary>
    public void ReplaceTrashFailures(IEnumerable<ViewTrashEmptyFailureDto> failed) =>
        _trashFailures = failed.GroupBy(item => item.ItemId).ToDictionary(group => group.Key, group => group.First().Reason);

    /// <summary>An item that was restored from Trash no longer carries a "couldn't delete" note.</summary>
    public void ClearTrashFailures(IEnumerable<Guid> itemIds)
    {
        foreach (var id in itemIds)
        {
            _trashFailures.Remove(id);
        }
    }

    public IReadOnlyList<Guid> TakePendingNewGalleryItems()
    {
        var result = PendingNewGalleryItems;
        PendingNewGalleryItems = [];
        return result;
    }
}

public sealed class ViewAssetDragService
{
    public IReadOnlyList<Guid> AssetIds { get; private set; } = [];
    public bool HasItems => AssetIds.Count > 0;

    public void Begin(IEnumerable<Guid> assetIds) => AssetIds = [.. assetIds.Distinct()];
    public void Clear() => AssetIds = [];
}
