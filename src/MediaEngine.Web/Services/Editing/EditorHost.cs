using MediaEngine.Contracts.Details;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Theming;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Services.Editing;

/// <summary>
/// What a page tells the pop-over editor about the item it shows: whether the person may edit it, how to load its fields, where it sits
/// in its family, and what to refresh when something was saved. A page makes one and hands it to <see cref="EditorHost.OpenAsync(EditorBinding, Guid, EditTool?, IReadOnlyList{EditTrailItem}?, string?)"/>
/// when the person presses Edit; the page itself never enters an "editing" state.
/// </summary>
public sealed class EditorBinding
{
    private readonly DeviceContextService _device;
    private EditTrailCatalog _catalog = EditTrailCatalog.Empty;

    public EditorBinding(DeviceContextService device)
    {
        _device = device;
    }

    /// <summary>The page's own item (Guid.Empty for a Universe, which is addressed by its Wikidata id).</summary>
    public Guid EntityId { get; set; }

    /// <summary>The Engine's own answer: may this person edit this item (the page reads it from the item's "Edit" action).</summary>
    public bool HasPermission { get; set; }

    /// <summary>Why Edit is unavailable right now, for the disabled entry's tooltip.</summary>
    public string? UnavailableReason { get; set; }

    /// <summary>Permission and a device that is allowed to edit items (desktop, tablet or phone).</summary>
    public bool CanEdit => HasPermission && EditorDeviceRule.CanEditItems(_device);

    /// <summary>True on pages whose items keep a change history (not the Universe pages): only then does the pop-over offer History.</summary>
    public bool ShowHistory { get; set; }

    /// <summary>True when the item has not been matched yet, so the pop-over opens on Match instead of Details.</summary>
    public bool IsUnmatched { get; set; }

    /// <summary>The editor media type used when rows are ticked (Renumber and Match need it).</summary>
    public string? BulkMediaType { get; set; }

    /// <summary>
    /// The Wikidata ID of the Universe the page shows, or of the Universe a character, place or faction on the page belongs to (universal editor v4,
    /// WP11). When set, the pop-over draws the Universe rail (the Universe and its kinds as dropdowns) and loads whichever of them the person
    /// picks, so the page needs no loader of its own.
    /// </summary>
    public string? UniverseQid { get; set; }

    /// <summary>The Universe the page's item belongs to, for "Open Universe" in the Match tab (v4 D17); null when the item has none.</summary>
    public Func<EditorUniverseLink?>? UniverseLink { get; set; }

    /// <summary>A show's video clips, for "Move to episode" in the Match tool.</summary>
    public IReadOnlyList<DetailExtraCardViewModel>? Extras { get; set; }

    /// <summary>Extra read-only content the page adds under the Details fields (a Universe lists its Series there).</summary>
    public RenderFragment? DetailsExtra { get; set; }

    /// <summary>The items the trail can switch between; set whenever the page's item changes.</summary>
    public EditTrailCatalog Catalog
    {
        get => _catalog;
        set
        {
            _catalog = value ?? EditTrailCatalog.Empty;
            CatalogChanged?.Invoke(this);
        }
    }

    internal event Action<EditorBinding>? CatalogChanged;

    /// <summary>Loads the fields of whatever the person is editing now (the page's item, or another item the trail switched to).</summary>
    public Func<Task>? LoadFields { get; set; }

    /// <summary>Loads the fields of an item the person switched to. True when it is ready.</summary>
    public Func<EditTrailItem, Task<bool>>? OpenItem { get; set; }

    /// <summary>The item being edited changed; the page moves anything of its own that follows it.</summary>
    public Func<Task>? ItemSwitched { get; set; }

    /// <summary>Save changes went through: the page refreshes what it shows.</summary>
    public Func<Task>? Saved { get; set; }

    /// <summary>A tool committed a change on its own (a match): the page refreshes what it shows.</summary>
    public Func<Task>? SectionCommitted { get; set; }

    /// <summary>
    /// A delete from the editor closed the editor (the item had no parent to move to) and has something to say, such as files left on disk:
    /// the window is gone, so the page shows the line where the person lands.
    /// </summary>
    public Func<string, Task>? DeletedWithNotice { get; set; }

    /// <summary>The editor media types of the page's items, which say which library's file setting applies.</summary>
    public Func<IReadOnlyList<string>>? MediaTypes { get; set; }

    /// <summary>Where the page's item sits when the pop-over opens on it.</summary>
    public Func<IReadOnlyList<EditTrailItem>>? Trail { get; set; }

    /// <summary>A row's own Edit: opens the pop-over on the page's item with that row ticked in the bulk panel.</summary>
    public Func<BulkEditRow, Task<bool>>? EditRowAsync { get; set; }
}

/// <summary>What became of a deleted supporting file. <see cref="Deleted"/> false means the record is still in the Library and <see cref="Message"/> says why.</summary>
/// <param name="Disk">One of <see cref="SupportingFileDiskOutcomes"/> for the file on disk; null when nothing was removed.</param>
public sealed record SupportingFileDeleteResult(bool Deleted, string? Disk, string? Reason, string? Message);

/// <summary>A Universe an item belongs to: its Wikidata id, its name and, when known, its picture.</summary>
public sealed record EditorUniverseLink(string Qid, string Name, string? ImageUrl = null);

/// <summary>What a list needs to know when the pop-over it opened over itself closes (universal editor v3 WP3).</summary>
/// <param name="Changed">True when something was saved or committed (a match, a field) while the pop-over was open.</param>
/// <param name="ItemIds">Every item the pop-over was on or had ticked, so a list can refresh just those rows.</param>
/// <param name="PageRefreshed">True when the host already refreshes the page behind through its binding (a picture was chosen and nothing was saved), so a list that reloads when <paramref name="Changed"/> is true must not reload a second time.</param>
public sealed record EditorClosedEventArgs(bool Changed, IReadOnlyList<Guid> ItemIds, bool PageRefreshed = false);

/// <summary>
/// The one universal editor of the Dashboard: the field session, the staged changes, the saver, the artwork picker session and the
/// permission answer all live here, once per circuit, so the pop-over can open over any page (an item page, a Universe, a list) without
/// that page being put into an "editing" state first (universal editor v3, D1 and D6). A page binds itself with an
/// <see cref="EditorBinding"/> and presses <see cref="OpenAsync(Guid, EditTool?, IReadOnlyList{EditTrailItem}?, string?)"/>; the layout
/// draws the window from this service.
/// </summary>
/// <remarks>
/// While the editor is open it registers itself as a leave guard of the details overlay, so closing the overlay (Back, a link) first asks
/// "Unsaved changes" and only then lets the overlay go.
/// </remarks>
public sealed class EditorHost : IDisposable
{
    private readonly IEngineApiClient _api;
    private readonly IServiceProvider _services;
    private readonly ILogger<EditorHost> _logger;
    private EditorBinding? _binding;
    private IReadOnlyList<EditTrailItem>? _openTrail;
    private IDisposable? _overlayGuard;
    private DetailsOverlayState? _overlayWithGuard;
    private EditTool? _lastTool;
    private bool _bulkWasOpen;
    private bool _disposed;
    private bool _wasOpen;
    private bool _changedWhileOpen;
    private bool _artworkAppliedWhileOpen;
    private int _deleting;
    private readonly HashSet<Guid> _touched = [];

    /// <summary>The files browser for reading only (the details page's Extras "See all"): it never stages a change, so it gets a list of its own that is never saved.</summary>
    public static EditorFileBrowserState CreateReadOnlyFileBrowser(IEngineApiClient api) => new(api, () => new PendingEditList());

    public EditorHost(
        IEngineApiClient api,
        DeviceContextService device,
        IServiceProvider services,
        ILogger<EditorHost> logger)
    {
        _api = api;
        _services = services;
        _logger = logger;
        Mode = new EditingModeContext(device, new ItemFieldEditSession(api, logger))
        {
            Loader = LoadActiveAsync,
            AskSaveOrDiscard = () => AskSaveOrDiscard?.Invoke() ?? Task.FromResult(SaveOrDiscardChoice.Cancel),
        };
        Session = new EditSessionState(new PendingEditList());
        Flow = new EditSessionFlow(
            Session,
            Mode,
            new EditSessionSaver(api),
            () => _openTrail ?? _binding?.Trail?.Invoke() ?? [new EditTrailItem(Mode.Fields.EntityId, "This item", "Item")],
            () => ConfirmDiscard?.Invoke() ?? Task.FromResult(false))
        {
            Saved = OnSavedAsync,
            MediaTypes = () => _binding?.MediaTypes?.Invoke() ?? [],
            OpenItem = OpenItemAsync,
            OpenFailureReason = () => Mode.Fields.LoadError,
            ItemSwitched = () => _binding?.ItemSwitched?.Invoke() ?? Task.CompletedTask,
        };
        Picker = new ArtworkPickerSession(api, Session, Mode.Fields, new ArtworkEditPreview(), ApplyArtworkAsync, logger);
        Batch = new BulkEditSelection { RefreshAsync = () => _binding?.SectionCommitted?.Invoke() ?? Task.CompletedTask };
        Family = new EditorFamilyState(api, logger);
        Universe = new EditorUniverseState(api, logger);
        FileBrowser = new EditorFileBrowserState(api, () => Session.Pending)
        {
            ItemsDeleted = async removed =>
            {
                await ItemsDeletedAsync(removed);
                await NotifyCommittedAsync();
            },
        };
        FileBatch = new EditorFileBatch();
        EpisodeSelect = new EditorEpisodeSelect(api, logger);
        Picker.EpisodeSource = async () => Session.ActiveItem is { } active
            ? (await Family.LeavesUnderAsync(active.EntityId)).ToList()
            : [];

        HeaderHooks.OpenSupportingFile = async fileId => await OpenSupportingFileAsync(fileId);
        HeaderHooks.CanSelectEpisodes = () => Mode.IsOn && Session.IsActive && Mode.CanEdit;
        HeaderHooks.OpenEpisodeSelect = request => OpenEpisodeSelectAsync(request);
        Flow.OpenSupportingFile = OpenSupportingFileAsync;
        Mode.Changed += OnModeChanged;
        Session.Changed += OnSessionChanged;
        Picker.Changed += RaiseChanged;
        Picker.Applied += OnArtworkApplied;
        Flow.Changed += RaiseChanged;
        Batch.Changed += OnBatchChanged;
        Family.Changed += RaiseChanged;
        Universe.Changed += RaiseChanged;
        FileBrowser.Changed += RaiseChanged;
        FileBatch.Changed += RaiseChanged;
        EpisodeSelect.Changed += RaiseChanged;
        Mode.Fields.Changed += SyncFamily;
    }

    // The title a supporting file being opened belongs to. The switch hands the item loader only the file, so the owner is kept here while it runs
    // and after it (a failed switch puts the file that was open back).
    private Guid _fileOwner;

    /// <summary>
    /// A supporting file was chosen in the header (universal editor v5 WP7): the editor moves to it, keeping every staged change, with the
    /// owner's trail and the file as its last step. Does nothing while no title is being edited.
    /// </summary>
    private async Task<bool> OpenSupportingFileAsync(Guid fileId)
    {
        if (!Session.IsActive || fileId == Guid.Empty)
        {
            return false;
        }

        // A file staged under another title (Review's Edit on its row) opens under that title, not the one the editor happens to be on.
        var owner = StagedOwnerOf(fileId) ?? OwnerOfActive();
        if (owner is null)
        {
            return false;
        }

        var name = Mode.Fields.Header?.Level.SupportingFiles.Files.FirstOrDefault(file => file.Id == fileId)?.Title
                   ?? Session.ItemName(fileId)
                   ?? "Supporting file";
        _fileOwner = owner.Value.Id;
        return await Flow.SwitchToAsync([.. owner.Value.Trail, new EditTrailItem(fileId, name, EditTrailKinds.SupportingFile)]);
    }

    // The title a file with staged changes belongs to and the trail that leads to it, when that is not the title the editor is on.
    private (Guid Id, IReadOnlyList<EditTrailItem> Trail)? StagedOwnerOf(Guid fileId)
    {
        if (Session.Pending.FindSupportingFile(fileId)?.TitleId is not { } titleId || titleId == Guid.Empty || OwnerOfActive()?.Id == titleId)
        {
            return null;
        }

        return (titleId, Session.TrailTo(titleId) ?? [new EditTrailItem(titleId, Session.ItemName(titleId) ?? "Item", "Item")]);
    }

    // The title the editor is on, or the title of the supporting file it is on, with the trail that leads to it.
    private (Guid Id, IReadOnlyList<EditTrailItem> Trail)? OwnerOfActive()
    {
        var trail = Session.Trail;
        if (trail.Count == 0)
        {
            return null;
        }

        if (trail[^1].Kind == EditTrailKinds.SupportingFile)
        {
            var above = trail.Take(trail.Count - 1).ToList();
            return above.Count == 0 ? null : (above[^1].EntityId, above);
        }

        return (trail[^1].EntityId, trail);
    }

    /// <summary>The permission, device and unsaved-input rules of the editor; the window is open exactly while <see cref="IsOpen"/>.</summary>
    public EditingModeContext Mode { get; }

    /// <summary>The staged changes, the item being edited and the open tool.</summary>
    public EditSessionState Session { get; }

    /// <summary>What the person does with the staged changes: pick a tool, switch item, leave, review and save.</summary>
    public EditSessionFlow Flow { get; }

    /// <summary>The Artwork tool's session.</summary>
    public ArtworkPickerSession Picker { get; }

    /// <summary>The rows ticked for the bulk panel; what it stages goes into the same pending list as one item's edits.</summary>
    public BulkEditSelection Batch { get; }

    /// <summary>The family behind the header: this show, album or series and its seasons, episodes or tracks (universal editor v4 D2).</summary>
    public EditorFamilyState Family { get; }

    /// <summary>The rail of the Universe editor: the Universe, its kinds with counts, and the things of each kind (universal editor v4, WP11).</summary>
    public EditorUniverseState Universe { get; }

    /// <summary>The supporting-files browser's filters, page and ticks (universal editor v5 WP8). They stay while the browser is closed to edit the ticked files.</summary>
    public EditorFileBrowserState FileBrowser { get; }

    /// <summary>"Editing N files": the ticked supporting files edited together in the editor window (screen F).</summary>
    public EditorFileBatch FileBatch { get; }

    /// <summary>"Select episodes": the ticked list of one season's episodes (or one section's videos) shown in the window before "Editing N episodes" (spec details-page-bottom D9).</summary>
    public EditorEpisodeSelect EpisodeSelect { get; }

    /// <summary>The season or section the ticked rows of "Editing N episodes" were chosen from; null when they were ticked anywhere else. It lets the panel offer "Choose episodes" to go back to the list.</summary>
    public EpisodeSelectRequest? PickedFrom { get; private set; }

    /// <summary>
    /// "Select episodes" was chosen in the Season (or Section) dropdown: the window shows that season's episodes as a ticked list. Refused (false)
    /// when the editor is not open, the device may not edit items (a TV, an unknown device), the profile may not edit, or no session is active;
    /// the dropdown hides the entry in those cases, and this is the check behind it. Rows already ticked stay ticked.
    /// </summary>
    public async Task<bool> OpenEpisodeSelectAsync(EpisodeSelectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed || !Mode.IsOn || !Session.IsActive || !Mode.CanEdit)
        {
            return false;
        }

        // An open section settles first, as it does before the several-items panel opens.
        if (Mode.SectionOpen && !await Mode.CloseSectionAsync())
        {
            return false;
        }

        await EpisodeSelect.OpenAsync(request, Batch.Ids);
        return true;
    }

    /// <summary>
    /// "Edit N episodes" in the ticked list: the ticked rows become the editor's several-items selection and its ordinary "Editing N episodes"
    /// panel opens, which stages into the same pending list; nothing is saved here. False when nothing is ticked or the editor may not edit.
    /// </summary>
    public bool EditSelectedEpisodes()
    {
        var rows = EpisodeSelect.TickedRows();
        if (rows.Count == 0 || EpisodeSelect.Request is not { } request || !Mode.IsOn || !Session.IsActive || !Mode.CanEdit)
        {
            return false;
        }

        PickedFrom = request;
        Batch.MediaType = request.MediaType;
        Batch.Replace(rows);
        Batch.OpenPanel(BulkPanelKind.Edit);
        EpisodeSelect.Close();
        return true;
    }

    /// <summary>Where the header's supporting-file rows and the folder button lead; the viewer and the folder browser register here when they are built.</summary>
    public EditorHeaderHooks HeaderHooks { get; } = new();

    /// <summary>How the window asks "Save or discard?" (set by the layout's pop-over, which owns the dialogs). Unset, unsaved input keeps the person where they are.</summary>
    public Func<Task<SaveOrDiscardChoice>>? AskSaveOrDiscard { get; set; }

    /// <summary>How the window asks "Unsaved changes"; true means discard them (set by the layout's pop-over). Unset, the person stays.</summary>
    public Func<Task<bool>>? ConfirmDiscard { get; set; }

    /// <summary>The page the editor currently belongs to; null when no page has bound itself.</summary>
    public EditorBinding? Binding => _binding;

    /// <summary>
    /// True while a delete started from the editor is running, from the question to the end of <see cref="ItemsDeletedAsync"/>. The page
    /// behind hears the Engine's "removed" event during that time and must leave it to the editor, which moves to the item's parent, rather
    /// than tell the person someone else deleted it.
    /// </summary>
    public bool IsDeleting => _deleting > 0;

    /// <summary>Marks a delete started from the editor as running until the returned scope is disposed (nests; always dispose in a finally or <c>using</c>).</summary>
    public IDisposable MarkDeleting()
    {
        _deleting++;
        var ended = false;
        return new DeletingScope(() =>
        {
            if (!ended)
            {
                ended = true;
                _deleting--;
            }
        });
    }

    private sealed class DeletingScope(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>True while the pop-over is showing.</summary>
    public bool IsOpen => Mode.IsOn;

    /// <summary>Raised whenever the pop-over's content may need to be drawn again.</summary>
    public event Action? Changed;

    internal event Action<Guid>? PrivateWorldChanged;
    internal void RefreshPrivateWorld(Guid titleId) => PrivateWorldChanged?.Invoke(titleId);

    /// <summary>
    /// Raised once each time the pop-over closes, whatever opened it (a list row's Edit, Fix, a page). A list subscribes while it is on
    /// screen and refreshes the rows named in the event when something changed, so the person is never taken away from it.
    /// </summary>
    public event Action<EditorClosedEventArgs>? Closed;

    /// <summary>The field the pop-over should put the cursor in once it has drawn it (the player's lyrics button asks for Lyrics); null when none was asked for.</summary>
    public string? FocusField { get; private set; }

    /// <summary>Asks for the cursor to land in the field with this key when the pop-over shows it.</summary>
    public void RequestFocus(string? fieldKey) => FocusField = string.IsNullOrWhiteSpace(fieldKey) ? null : fieldKey.Trim();

    /// <summary>The pop-over found the field (or gave up): the request is spent.</summary>
    public void ClearFocusRequest() => FocusField = null;

    /// <summary>
    /// Hands a line about a delete to the page behind, for when the delete closed the editor and the window can no longer show it.
    /// False when no page is bound or the page has no place for it.
    /// </summary>
    public async Task<bool> HandNoticeToPageAsync(string notice)
    {
        if (_binding?.DeletedWithNotice is not { } show)
        {
            _logger.LogWarning("A delete had a line to show ({HasBinding}) but the page behind has no place for it; the person will not see it", _binding is not null ? "page without a notice place" : "no page bound");
            return false;
        }

        await show(notice);
        return true;
    }

    /// <summary>A tool committed a change on its own (a match went through): the page behind refreshes and the closing event says something changed.</summary>
    public async Task NotifyCommittedAsync()
    {
        _changedWhileOpen = true;
        if (_binding?.SectionCommitted is { } committed)
        {
            await committed();
        }
    }

    /// <summary>
    /// Items were deleted from the editor (universal editor v4 D13); the Engine has already done it. Unsaved changes on them are dropped, they
    /// leave the ticked rows and the family tree, and changes on every other item stay staged. When the item being edited, or one above it,
    /// is among them the editor moves to the nearest item above that is still there, or closes when there is none.
    /// </summary>
    public async Task ItemsDeletedAsync(IReadOnlyCollection<Guid> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);
        if (removed.Count == 0)
        {
            return;
        }

        _changedWhileOpen = true;
        foreach (var id in removed)
        {
            _touched.Add(id);
            Session.Pending.RemoveForItem(id);
        }

        // What was staged on a deleted supporting file goes with it (the changes name the file, not the title).
        Session.Pending.RemoveForSupportingFiles([.. removed]);

        Batch.Replace(Batch.Rows.Where(row => !removed.Contains(row.Id)));
        FileBatch.Remove([.. removed]);
        Family.Remove(removed);
        if (!Mode.IsOn || !Session.IsActive)
        {
            return;
        }

        var trail = Session.Trail;
        var gone = -1;
        for (var index = 0; index < trail.Count; index++)
        {
            if (removed.Contains(trail[index].EntityId))
            {
                gone = index;
                break;
            }
        }

        if (gone < 0)
        {
            return;
        }

        // Whatever the person had typed into the deleted item goes with it, without a question.
        Mode.CloseSection();
        if (gone > 0 && await Flow.SwitchToAsync([.. trail.Take(gone)]))
        {
            return;
        }

        await Flow.LeaveAsync();
    }

    /// <summary>
    /// Deletes a character, place or faction that someone added by hand, at once (universal editor v4, WP11): the Engine removes it, the staged
    /// changes for it go, the editor moves to the Universe and the rail counts again. False when the Engine refused.
    /// </summary>
    public async Task<bool> DeleteUniverseThingAsync(Guid id, CancellationToken ct = default)
    {
        if (id == Guid.Empty || !await _api.DeleteEditorUniverseThingAsync(id, ct))
        {
            return false;
        }

        await ItemsDeletedAsync([id]);
        await UniverseAsync(Universe.RefreshAsync(ct));
        if (_binding?.Saved is { } saved)
        {
            await saved();
        }

        return true;
    }

    /// <summary>
    /// Deletes the supporting file the editor is on, at once (universal editor v5 WP7): the Engine removes the record and handles the file on disk
    /// by the library's file rules, the staged changes for it go, and the editor moves back to the title it belongs to. Null when the Engine
    /// refused or could not be reached (nothing changed); otherwise what became of the file on disk.
    /// </summary>
    public async Task<SupportingFileDeleteResult?> DeleteSupportingFileAsync(Guid titleId, Guid fileId, CancellationToken ct = default)
    {
        if (titleId == Guid.Empty || fileId == Guid.Empty)
        {
            return null;
        }

        var outcome = await _api.DeleteSupportingFilesAsync(
            titleId, new SupportingFileBulkDeleteRequest { Ids = [fileId.ToString("D")] }, ct);
        if (outcome.Value is not { } answer)
        {
            return new SupportingFileDeleteResult(false, null, null, outcome.Message);
        }

        var item = answer.Results.FirstOrDefault();
        var removed = item is { Status: SupportingFileBulkStatuses.Removed } || item is { Status: SupportingFileBulkStatuses.NotFound };
        if (!removed)
        {
            return new SupportingFileDeleteResult(false, null, item?.Reason, item?.Reason);
        }

        await ItemsDeletedAsync([fileId]);
        await NotifyCommittedAsync();
        return new SupportingFileDeleteResult(true, item?.Disk, item?.Reason, null);
    }

    /// <summary>Makes <paramref name="binding"/> the page the editor serves. A page binds right before it opens the editor.</summary>
    public void Bind(EditorBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (ReferenceEquals(_binding, binding))
        {
            ApplyBinding(binding);
            return;
        }

        if (_binding is not null)
        {
            _binding.CatalogChanged -= OnCatalogChanged;
        }

        _binding = binding;
        binding.CatalogChanged += OnCatalogChanged;
        ApplyBinding(binding);
    }

    /// <summary>A page is going away. When the editor is open on it, the editor goes with it (the leave guards have already asked).</summary>
    public void Unbind(EditorBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (!ReferenceEquals(_binding, binding))
        {
            return;
        }

        binding.CatalogChanged -= OnCatalogChanged;
        _binding = null;
        if (Mode.IsOn)
        {
            Mode.Leave();
        }

        // Rows ticked on a page or list that is going away must not wait for the next one.
        Batch.Clear();
        RaiseChanged();
    }

    /// <summary>Opens the pop-over for the bound page's item (see <see cref="OpenAsync(EditorBinding, Guid, EditTool?, IReadOnlyList{EditTrailItem}?, string?)"/>).</summary>
    public Task<bool> OpenAsync(Guid entityId, EditTool? tool = null, IReadOnlyList<EditTrailItem>? trail = null, string? artworkSlot = null) =>
        _binding is { } binding ? OpenAsync(binding, entityId, tool, trail, artworkSlot) : Task.FromResult(false);

    /// <summary>
    /// Opens the pop-over at once (its skeleton shows while the item's fields load) and then opens the right tool: the one asked for, else
    /// Match when the item is not matched yet, else Details. Refused (false) when the person or the device may not edit. Pressing Edit
    /// while the pop-over is already open on another item moves to that item and keeps every staged change. True when the pop-over is open
    /// afterwards, even if the Engine could not be reached (the window then shows the reason and Try again).
    /// </summary>
    /// <param name="entityId">The item to edit; Guid.Empty for a Universe, which the page's loader addresses by Wikidata id.</param>
    /// <param name="tool">The tool to open; null chooses Match for an unmatched item and Details otherwise.</param>
    /// <param name="trail">Where the item sits, outermost first; null asks the page's binding.</param>
    /// <param name="artworkSlot">For the Artwork tool, the picture to start on (CoverArt, Background, Logo).</param>
    public async Task<bool> OpenAsync(EditorBinding binding, Guid entityId, EditTool? tool = null, IReadOnlyList<EditTrailItem>? trail = null, string? artworkSlot = null)
    {
        ArgumentNullException.ThrowIfNull(binding);
        Bind(binding);
        if (!Mode.CanEdit)
        {
            return false;
        }

        if (Mode.IsOn)
        {
            return await ReopenAsync(entityId, tool, trail, artworkSlot);
        }

        _openTrail = trail;
        Task<bool> entering;
        try
        {
            // Turning the mode on raises its change synchronously, which starts the session: the window can draw before the fields arrive.
            entering = Mode.EnterAsync();
            if (Session.IsActive)
            {
                Session.SetTool(EditTool.Details);
            }

            if (!await entering)
            {
                return false;
            }
        }
        finally
        {
            _openTrail = null;
        }

        if (!Mode.IsOn || !Session.IsActive)
        {
            return false;
        }

        if (!Mode.Fields.Loaded)
        {
            // The Engine could not be reached: the window stays open on Details with its plain error line and Try again.
            return true;
        }

        await ShowToolAsync(tool, artworkSlot);
        return Mode.IsOn;
    }

    /// <summary>Loads the item again after the Engine could not be reached (the window's "Try again").</summary>
    public async Task RetryLoadAsync()
    {
        if (!Mode.IsOn || Mode.Fields.Loading || (_binding?.LoadFields is null && _binding?.UniverseQid is null))
        {
            return;
        }

        await LoadActiveAsync();
        if (Mode.Fields.Loaded && Session.IsActive && Session.ActiveTool == EditTool.Details && !Mode.SectionOpen)
        {
            Mode.OpenSection(EditingSection.Details);
        }

        RaiseChanged();
    }

    /// <summary>
    /// Esc, the backdrop or the window's X: closes an open tool first, then the window itself, asking "Unsaved changes"
    /// when something is staged. False means the person stayed.
    /// </summary>
    public async Task<bool> RequestCloseAsync()
    {
        if (!Mode.IsOn)
        {
            return true;
        }

        if (await Flow.HandleEscapeAsync())
        {
            return !Mode.IsOn;
        }

        return await Flow.LeaveAsync();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseOverlayGuard();
        Mode.Changed -= OnModeChanged;
        Session.Changed -= OnSessionChanged;
        Picker.Changed -= RaiseChanged;
        Flow.Changed -= RaiseChanged;
        Batch.Changed -= OnBatchChanged;
        Family.Changed -= RaiseChanged;
        Universe.Changed -= RaiseChanged;
        EpisodeSelect.Changed -= RaiseChanged;
        Mode.Fields.Changed -= SyncFamily;
        if (_binding is not null)
        {
            _binding.CatalogChanged -= OnCatalogChanged;
        }

        Flow.Dispose();
        Mode.Dispose();
    }

    private async Task<bool> ReopenAsync(Guid entityId, EditTool? tool, IReadOnlyList<EditTrailItem>? trail, string? artworkSlot)
    {
        if (entityId != Guid.Empty && Session.ActiveItem?.EntityId != entityId)
        {
            var moved = trail is { Count: > 0 } ? await Flow.SwitchToAsync(trail) : await Flow.SwitchToAsync(entityId);
            if (!moved)
            {
                return false;
            }
        }

        if (tool is { } requested && Session.ActiveTool != requested)
        {
            await ShowToolAsync(requested, artworkSlot);
        }

        return Mode.IsOn;
    }

    private async Task ShowToolAsync(EditTool? requested, string? artworkSlot)
    {
        var chosen = requested ?? (_binding is { IsUnmatched: true } && Mode.Fields.CanMatch ? EditTool.Match : EditTool.Details);
        switch (chosen)
        {
            case EditTool.Artwork when artworkSlot is not null && Mode.Fields.CanEditArtwork:
                if (await Mode.ShowSectionAsync(EditingSection.Artwork, artworkSlot) && Session.IsActive)
                {
                    Session.SetTool(EditTool.Artwork);
                }

                break;
            case EditTool.Details:
                Mode.OpenSection(EditingSection.Details);
                break;
            default:
                await Flow.SelectToolAsync(chosen);
                break;
        }
    }

    private void ApplyBinding(EditorBinding binding)
    {
        Mode.HasPermission = binding.HasPermission;
        Mode.UnavailableReason = binding.UnavailableReason;
        Batch.MediaType = binding.BulkMediaType;
        Flow.Catalog = binding.Catalog;
    }

    private void OnCatalogChanged(EditorBinding binding)
    {
        if (ReferenceEquals(binding, _binding))
        {
            Flow.Catalog = binding.Catalog;
        }
    }

    // A picture was chosen in the Artwork tool and is already in the library (spec v7 D9). The page behind the window stays as it was until
    // the window closes, so only a note is kept here; the page refreshes once, on close.
    private void OnArtworkApplied()
    {
        _changedWhileOpen = true;
        _artworkAppliedWhileOpen = true;
        if (Session.ActiveItem is { } active && active.EntityId != Guid.Empty)
        {
            _touched.Add(active.EntityId);
        }
    }

    // A picture chosen in the Artwork tool goes through the same edit session as Save changes (the same check, permission and write-back), at
    // once and on its own list: nothing from the tool is staged for Review.
    /// <summary>
    /// "One cover for these songs" (universal editor v7 D9): the album's cover changes at once, like a picture chosen in the Artwork tool.
    /// The page behind the window refreshes when the window closes.
    /// </summary>
    public async Task<EditSessionSaveOutcome> ApplyBulkArtworkAsync(IReadOnlyList<ArtworkChoice> choices)
    {
        var outcome = await ApplyArtworkAsync(choices);
        if (outcome.Saved)
        {
            _changedWhileOpen = true;
            _artworkAppliedWhileOpen = true;
            foreach (var choice in choices)
            {
                _touched.Add(choice.EntityId);
            }
        }

        return outcome;
    }

    private Task<EditSessionSaveOutcome> ApplyArtworkAsync(IReadOnlyList<ArtworkChoice> choices)
    {
        // Gated like every other edit handler, not only the launcher: a device or profile that may not edit changes nothing.
        if (!Mode.CanEdit)
        {
            return Task.FromResult(EditSessionSaveOutcome.Unsaved(EditorDeviceRule.ItemMessage));
        }

        var pending = new PendingEditList();
        foreach (var choice in choices)
        {
            pending.SetArtwork(choice.EntityId, choice.Slot, choice.TargetId);
        }

        return new EditSessionSaver(_api).SaveAsync(pending);
    }

    private Task OnSavedAsync()
    {
        _changedWhileOpen = true;
        // The page refreshes after this save, and what it reads now includes any picture chosen earlier.
        _artworkAppliedWhileOpen = false;
        if (Session.ActiveItem is { } active)
        {
            // Some changes may have gone through while the editor stays open (others failed): the marks follow what is now in the library.
            _ = FamilyAsync(Family.RefreshAsync(active.EntityId));
        }

        return OnSavedForPageAsync();
    }

    private async Task OnSavedForPageAsync()
    {
        if (_binding?.UniverseQid is not null)
        {
            // The Universe's counts and lists follow what was saved (a thing added, hidden or renamed), and the item being edited starts its
            // next edit from the saved values.
            await UniverseAsync(Universe.RefreshAsync());
            await LoadActiveAsync();
        }

        if (_binding?.Saved is { } saved)
        {
            await saved();
        }
    }

    private async Task UniverseAsync(Task work)
    {
        try
        {
            await work;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The rail is a convenience; the right side keeps working without it.
            _logger.LogWarning(ex, "The editor's Universe rail could not be updated");
        }
    }

    // What the pop-over loads: the item the page bound itself to, or on a Universe page the Universe or the thing the person is on.
    private Task LoadActiveAsync()
    {
        if (_binding?.UniverseQid is { } qid)
        {
            return LoadUniverseItemAsync(qid, Session.ActiveItem);
        }

        return _binding?.LoadFields?.Invoke() ?? Task.CompletedTask;
    }

    private async Task LoadUniverseItemAsync(string qid, EditTrailItem? item)
    {
        if (item is not null && item.Kind != EditTrailKinds.Universe && item.EntityId != Guid.Empty)
        {
            await Mode.Fields.LoadSubjectAsync(item.EntityId);
        }
        else
        {
            await Mode.Fields.LoadUniverseSubjectAsync(qid);
        }

        // The Universe is first named before its fields arrive, without an id; once they have, the session knows it by the id its changes use.
        if (Mode.Fields.Loaded && Session.IsActive && Session.ActiveItem is { } active
            && active.EntityId == Guid.Empty && Mode.Fields.EntityId != Guid.Empty)
        {
            Session.SwitchItem([.. Session.Trail.Take(Math.Max(0, Session.Trail.Count - 1)), active with { EntityId = Mode.Fields.EntityId }]);
        }
    }

    private Task<bool> OpenItemAsync(EditTrailItem item)
    {
        if (item.Kind == EditTrailKinds.SupportingFile)
        {
            return OpenSupportingFileItemAsync(item);
        }

        if (_binding?.UniverseQid is { } qid)
        {
            return OpenUniverseItemAsync(qid, item);
        }

        return _binding?.OpenItem?.Invoke(item) ?? Task.FromResult(false);
    }

    private async Task<bool> OpenSupportingFileItemAsync(EditTrailItem item)
    {
        var owner = _fileOwner != Guid.Empty
            ? _fileOwner
            : Mode.Fields.SupportingFile?.TitleId ?? OwnerOfActive()?.Id ?? Guid.Empty;
        if (owner == Guid.Empty)
        {
            return false;
        }

        await Mode.Fields.LoadSupportingFileAsync(owner, item.EntityId);
        return Mode.Fields.Loaded && Mode.Fields.SupportingFile is not null;
    }

    private async Task<bool> OpenUniverseItemAsync(string qid, EditTrailItem item)
    {
        await LoadUniverseItemAsync(qid, item);
        return Mode.Fields.Loaded;
    }

    private void OnModeChanged()
    {
        if (Mode.IsOn && !_wasOpen)
        {
            _wasOpen = true;
            _changedWhileOpen = false;
            _artworkAppliedWhileOpen = false;
            _touched.Clear();
        }
        else if (!Mode.IsOn && _wasOpen)
        {
            // Leaving (Done, a device change, a removed title) ends the ticks and the bulk panel with them.
            _wasOpen = false;
            // A picture chosen with nothing saved refreshes the page through its binding; a list that reloads on a changed close is told, so the
            // page is read once per close, not twice.
            var refreshForArtwork = _artworkAppliedWhileOpen;
            var closed = new EditorClosedEventArgs(_changedWhileOpen, [.. _touched], refreshForArtwork && _binding?.SectionCommitted is not null);
            _artworkAppliedWhileOpen = false;
            _touched.Clear();
            Batch.Clear();
            FileBatch.Close();
            EpisodeSelect.Close();
            PickedFrom = null;
            FileBrowser.Reset();
            _bulkWasOpen = false;
            _lastTool = null;
            _fileOwner = Guid.Empty;
            FocusField = null;
            Family.Reset();
            Universe.Reset();
            SyncOverlayGuard();
            RaiseChanged();
            RaiseClosed(closed);
            if (refreshForArtwork)
            {
                _ = RefreshPageAfterArtworkAsync();
            }

            return;
        }

        SyncOverlayGuard();
        RaiseChanged();
    }

    // The window closed after a picture was chosen: the page behind shows it now, once (no stale copy of the show page or its tiles).
    private async Task RefreshPageAfterArtworkAsync()
    {
        try
        {
            if (_binding?.SectionCommitted is { } committed)
            {
                await committed();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The picture is already saved; a page that cannot refresh keeps what it showed until its next load.
            _logger.LogWarning(ex, "The page could not refresh after a picture was chosen in the editor");
        }
    }

    private void RaiseClosed(EditorClosedEventArgs closed)
    {
        if (Closed is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Action<EditorClosedEventArgs>>())
        {
            try
            {
                handler(closed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A list that cannot refresh must not break the editor closing; it keeps what it showed.
                _logger.LogWarning(ex, "A list could not refresh after the editor closed");
            }
        }
    }

    // The window asks "Unsaved changes" itself; the details overlay behind it asks through this guard when it is about to close
    // (browser Back, a link to another title), so the editor closes first and the overlay only goes if the person agreed.
    private void SyncOverlayGuard()
    {
        if (Mode.IsOn)
        {
            if (_overlayGuard is null && _services.GetService(typeof(DetailsOverlayState)) is DetailsOverlayState overlay)
            {
                _overlayWithGuard = overlay;
                _overlayGuard = overlay.RegisterDismissGuard(Flow);
            }

            return;
        }

        ReleaseOverlayGuard();
    }

    private void ReleaseOverlayGuard()
    {
        _overlayGuard?.Dispose();
        _overlayGuard = null;
        _overlayWithGuard = null;
    }

    /// <summary>True while the details overlay is open behind the editor, so it (not the window) asks about navigation.</summary>
    public bool OverlayGuardsNavigation => _overlayWithGuard?.IsOpen == true;

    // Leaving the Details tool (the window's other tool, or the panel closing) also closes the bulk panel; the ticks and staged changes stay.
    private void OnSessionChanged()
    {
        var tool = Session.ActiveTool;
        if (Mode.IsOn && Session.ActiveItem is { } active && active.EntityId != Guid.Empty)
        {
            _touched.Add(active.EntityId);
        }

        if (_lastTool == EditTool.Details && tool != EditTool.Details && Batch.Panel != BulkPanelKind.None)
        {
            _bulkWasOpen = false;
            Batch.ClosePanel();
        }

        _lastTool = tool;
        SyncFamily();
        RaiseChanged();
    }

    // The rail follows the item being edited: a new family is read when the item is not in the tree, and the parents above the item
    // (the page's trail, the Engine's scope chain) are opened so the item is in view. Films, standalone items, people and the like get none.
    // WP12: the rail itself is gone (the header's nav row replaced it), so this only keeps the family tree that the header cover (TrailTo), the
    // delete flow (ParentOf) and the bulk panel still read. Cut it to those reads, and drop the Universe rail branch, when the family state is
    // reworked; it was left whole here because the Universe editor and the bulk panel share it and WP9 is changing the Match side of that state.
    private void SyncFamily()
    {
        if (_disposed)
        {
            return;
        }

        if (Mode.IsOn && Session.IsActive && _binding?.UniverseQid is { } universeQid)
        {
            // A Universe, or a character, place or faction of one: the header shows the Universe's kinds.
            if (Family.Visible)
            {
                _ = FamilyAsync(Family.EnsureAsync(Guid.Empty));
            }

            _ = UniverseAsync(Universe.EnsureAsync(universeQid));
            return;
        }

        if (Universe.Visible)
        {
            Universe.Reset();
        }

        // A supporting file has no family of its own: the tree that is read is its owner's.
        var onFile = Session.ActiveItem?.Kind == EditTrailKinds.SupportingFile;
        var trail = onFile ? Session.Trail.Take(Math.Max(0, Session.Trail.Count - 1)).ToList() : Session.Trail;
        var active = trail.Count == 0 ? Guid.Empty : trail[^1].EntityId;
        var mediaTypes = _binding?.MediaTypes?.Invoke() ?? [];
        var noFamily = !Mode.IsOn || !Session.IsActive || Batch.Panel != BulkPanelKind.None ||
                        mediaTypes.Count > 0 && mediaTypes.All(type => type is "Movies" or "Photos");
        if (noFamily)
        {
            if (Family.Visible)
            {
                _ = FamilyAsync(Family.EnsureAsync(Guid.Empty));
            }

            return;
        }

        var parents = trail.Take(Math.Max(0, trail.Count - 1)).Select(item => item.EntityId)
            .Concat(Mode.Fields.ScopeChain.Select(item => item.EntityId));
        _ = FamilyAsync(Family.EnsureAsync(active, parents));
    }

    private async Task FamilyAsync(Task work)
    {
        try
        {
            await work;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The tree is a convenience; the right side keeps working without it.
            _logger.LogWarning(ex, "The editor's family tree could not be updated");
        }
    }

    // A bulk panel was asked for, or the ticks ended: open the Details tool for it (settling an open section first), or close the tool
    // again when the last ticked row went and the panel was only there for them.
    private void OnBatchChanged() => _ = SyncBulkPanelAsync();

    private async Task SyncBulkPanelAsync()
    {
        try
        {
            if (_disposed)
            {
                return;
            }

            if (Batch.Panel != BulkPanelKind.None)
            {
                if (!Mode.IsOn && _binding is { CanEdit: true } binding)
                {
                    // The bar's Edit, Match or Move on rows ticked on a page or a list: the pop-over opens for them, over that page or list.
                    await OpenAsync(binding, binding.EntityId, EditTool.Details);
                }

                if (Mode is not { IsOn: true, CanEdit: true } || !Session.IsActive)
                {
                    Batch.ClosePanel();
                    return;
                }

                if (Mode.SectionOpen && !await Mode.CloseSectionAsync())
                {
                    Batch.ClosePanel();
                    return;
                }

                foreach (var id in Batch.Ids)
                {
                    _touched.Add(id);
                }

                _bulkWasOpen = true;
                if (Session.ActiveTool != EditTool.Details)
                {
                    Session.SetTool(EditTool.Details);
                }
            }
            else if (_bulkWasOpen)
            {
                _bulkWasOpen = false;
                if (Session.IsActive && Session.ActiveTool == EditTool.Details && !Mode.SectionOpen)
                {
                    Session.SetTool(null);
                }
            }

            RaiseChanged();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The bulk panel could not follow the ticked rows");
        }
    }

    private void RaiseChanged() => Changed?.Invoke();
}
