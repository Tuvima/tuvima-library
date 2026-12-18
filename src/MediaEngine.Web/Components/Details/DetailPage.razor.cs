using System.Text.RegularExpressions;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Profiles;
using MediaEngine.Contracts.Progress;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Contracts.Settings;
using MediaEngine.Contracts.Universe;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Web.Components.Collections;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Ui;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Components.Details;

public partial class DetailPage
{
    // Core state: the parameters the host passes, the tab and presentation values derived from the model, the lifecycle (bind the editor on start, unbind and unsubscribe on dispose), and the page-level view helpers.

    [Parameter, EditorRequired] public DetailPageViewModel? Model { get; set; }
    [Parameter] public string? ActiveTab { get; set; }
    [Parameter] public EventCallback<string> ActiveTabChanged { get; set; }

    /// <summary>The season of a show the page address names; a refresh asks the Engine for the show on that season.</summary>
    [Parameter] public Guid? SelectedSeasonId { get; set; }
    [Parameter] public EventCallback<Guid> SelectedSeasonChanged { get; set; }

    /// <summary>Raised with each payload this page fetches itself, so the host keeps the newest one.</summary>
    [Parameter] public EventCallback<DetailPageViewModel> ModelRefreshed { get; set; }
    [Parameter] public EventCallback<DetailAction> OnActionSelected { get; set; }
    private IReadOnlyList<DetailTab> VisibleTabs =>
        Model is null ? [] : DetailTabNavigation.GetVisibleTabs(Model).Select(tab =>
            tab.Key == "overview" && Model.EntityType == DetailEntityType.Person ? new DetailTab { Key = tab.Key, Label = L["Detail_Works"] } :
            tab.Key == "overview" && IsMusicAlbum ? new DetailTab { Key = tab.Key, Label = L["Common_Tracks"] } :
            tab.Key == "overview" && Model.PrimaryModule.Kind == DetailPrimaryModuleKind.Episodes
                ? new DetailTab { Key = tab.Key, Label = Model.SequencePlacement is { } placement && VideoFolderWording.IsVideoFolderList(placement.ContainerLabel, placement.ItemLabel) ? L["Detail_Lessons"] : L["Detail_Episodes"] } :
            tab.Key == "overview" && Model.PrimaryModule.Kind == DetailPrimaryModuleKind.CollectionItems
                ? new DetailTab { Key = tab.Key, Label = L["Detail_Items"] } : tab).ToList();

    private string CurrentActiveTab =>
        VisibleTabs.Any(tab => string.Equals(tab.Key, ActiveTab, StringComparison.OrdinalIgnoreCase))
            ? VisibleTabs.First(tab => string.Equals(tab.Key, ActiveTab, StringComparison.OrdinalIgnoreCase)).Key
            : VisibleTabs.FirstOrDefault()?.Key ?? "overview";

    private DetailPresentationCapabilities PresentationCapabilities =>
        DetailPresentationCapabilities.For(Model?.EntityType ?? DetailEntityType.Work);
    private bool IsMusicAlbum => PresentationCapabilities.IsMusicAlbum;
    private bool IsAudiobook => PresentationCapabilities.IsAudiobook
        || MediaKindClassifier.IsAudiobook(Model?.Facts?.MediaKind)
        || Model?.OwnedFormats.Any(format => format.FormatType == MediaFormatType.Audiobook) == true;
    private bool ShowDetailNavigation => VisibleTabs.Count > 0;

    // A Series or collection page: In order and Details tabs, the members as a numbered cover grid (spec group-pages-and-tiles D4).
    private bool IsGroupPage => Model is not null && GroupPageRules.IsGroupPage(Model.EntityType);
    // The Engine only offers "edit" to a person who may edit; the device rule is checked here again at the handler.
    private bool CanEditMedia => DeviceContext.CanEditItems && Model?.OverflowActions.Any(action =>
        !action.IsDisabled && action.Key is "edit" or "edit-media") == true;

    // The universal editor is one pop-over for the whole Dashboard (EditorHost, drawn by the layout); this page only binds itself to it when
    // the person presses Edit. These are the editor's own objects, shared by every page: they are never disposed here.
    private EditingModeContext _editing = default!;
    private EditSessionFlow _flow = default!;
    private ArtworkPickerSession _artworkPicker = default!;
    private BulkEditSelection _batch = default!;
    private EditorBinding _binding = default!;
    private Guid? _editingProfileId;

    protected override void OnInitialized()
    {
        _editing = Editor.Mode;
        _flow = Editor.Flow;
        _artworkPicker = Editor.Picker;
        _batch = Editor.Batch;
        _binding = new EditorBinding(DeviceContext)
        {
            ShowHistory = true,
            LoadFields = LoadEditingFieldsAsync,
            OpenItem = OpenEditItemAsync,
            ItemSwitched = AfterEditItemSwitchedAsync,
            Saved = RefreshAfterEditSavedAsync,
            SectionCommitted = RefreshAfterSectionCommitAsync,
            DeletedWithNotice = notice => InvokeAsync(() => _disposed ? Task.CompletedTask : LeaveOrShowRemovedAsync(notice)),
            MediaTypes = () => Model is null ? [] : [ResolveEditorMediaType(Model.EntityType, Model.PresentationContext)],
            Trail = EditTrail,
            // A row's own Edit (a track, an episode): a locked administrator is asked for the PIN before the window opens.
            EditRowAsync = async row =>
                await EditorDeviceRule.EnsureUnlockedForItemAsync(
                    Services.GetService<DashboardSessionAccessor>(), Services.GetService<IAdministratorSurfaceAccessService>())
                && await RowEditEntry.StartAsync(Editor, _binding, row),
            UniverseLink = () => Model?.UniverseLink is { Qid.Length: > 0 } link ? new EditorUniverseLink(link.Qid, link.Name) : null,
        };
        Orchestrator.OnLibraryItemsRemoved += OnLibraryItemsRemoved;
        LiveState.ManualMetadataSavedReceived += OnManualMetadataSaved;
        Editor.Closed += OnEditorClosedForLiveRefresh;
        Editor.Changed += OnEditorChanged;
        UpdateEditingEligibility();
    }

    // The staged changes changed (a field typed into, a picture picked): the hero and overview show them before Save changes, behind the
    // dimmed pop-over. Nothing else on the page moves.
    private void OnEditorChanged()
    {
        if (!_disposed && ReferenceEquals(Editor.Binding, _binding))
        {
            _ = InvokeAsync(StateHasChanged);
        }
    }

    private CollectionPresentationDialog? _presentationDialog;
    private MediaTileViewModel? _presentationItem;
    private Guid? _presentationFor;

    protected override async Task OnParametersSetAsync()
    {
        var presentationId = Model is { EntityType: DetailEntityType.Collection } && Guid.TryParse(Model.Id, out var collectionId)
            ? collectionId : (Guid?)null;
        if (_presentationFor != presentationId)
        {
            _presentationFor = presentationId;
            _presentationItem = null;
            if (presentationId is { } key)
            {
                var profile = await Orchestrator.GetActiveProfileAsync();
                var catalog = await ApiClient.GetVisibilityCatalogAsync(profile?.Id);
                if (_presentationFor == key && catalog?.FirstOrDefault(entry => entry.Id == key) is { } entry)
                {
                    _presentationItem = new MediaTileViewModel
                    {
                        Id = key,
                        Title = entry.Name,
                        CanManageVisibility = entry.CanManageVisibility,
                        CollectionHidden = entry.Hidden,
                        CollectionSourceName = entry.SourceName,
                        CollectionOrigin = entry.CollectionType is "Custom" or "Set" ? "Created" : "Automatic",
                    };
                }
            }
        }
        if (Model is { EntityType: DetailEntityType.Collection }
            && (Model.CollectionInfo?.IsSet == true || IsCuratedCollection)
            && Guid.TryParse(Model.Id, out var id) && _collectionSummaryFor != id)
        {
            _collectionSummaryFor = id;
            _collectionSummary = null;
            var profile = await Orchestrator.GetActiveProfileAsync();
            // The managed list evaluates administrator permissions as well as profile ownership.
            ManagedCollectionDto? summary = Model.CollectionInfo?.IsSet == true
                ? await ApiClient.GetCollectionSummaryAsync(id, profile?.Id)
                : (await ApiClient.GetManagedCollectionsAsync(profile?.Id)).FirstOrDefault(c => c.Id == id);
            if (_collectionSummaryFor == id)
            {
                _collectionSummary = summary;
            }
        }

        await LoadFilmVersionsAsync();
    }

    private Guid? _collectionSummaryFor;
    private ManagedCollectionDto? _collectionSummary;

    private DetailFilterState MemberFilters => _filters ??= new(L);
    private bool Sortable => !OnCredits && Members.Count > 1 &&
        (Model?.PrimaryModule.Kind == DetailPrimaryModuleKind.Works ||
         Model?.PrimaryModule.Kind == DetailPrimaryModuleKind.CollectionItems && Members.All(i => i.CollectionPosition is null));
    private string? _orderKey;
    private string? _sortFor;
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!Sortable || Model?.EntityType != DetailEntityType.Collection || _sortFor == Model.Id)
        {
            return;
        }

        var id = _sortFor = Model.Id;
        try
        {
            var profile = await Orchestrator.GetActiveProfileAsync();
            if (profile is null || Model?.Id != id)
            {
                return;
            }

            var key = _orderKey = $"detail-order:{profile.Id}:{id}";
            var order = await JS.InvokeAsync<string?>("localStorage.getItem", key);
            if (_orderKey == key && MemberFilters.Order == "default" && order is "title" or "reverse" or "newest" or "oldest")
            {
                MemberFilters.Order = order;
                StateHasChanged();
            }
        }
        catch (JSException) { /* Storage can be unavailable in a private browser. */ }
    }
    private DetailFilterState Filters => OnCredits ? (_creditFilters ??= new(L)) : (_filters ??= new(L));
    private DetailFilterState? _creditFilters;
    private bool OnCredits => CurrentActiveTab is "credits" or "people";
    private IEnumerable<EntityCreditViewModel> Credits => Model is null ? [] :
        (Model.FullContributorGroups.Count > 0 ? Model.FullContributorGroups : Model.ContributorGroups).SelectMany(g => g.Credits);
    private DetailFilterState? _filters;
    private bool Filterable => OnCredits || CurrentActiveTab == "overview" && Model?.PrimaryModule.Kind is
        DetailPrimaryModuleKind.Sequence or DetailPrimaryModuleKind.Episodes or
        DetailPrimaryModuleKind.CollectionItems or DetailPrimaryModuleKind.Works;
    private IReadOnlyList<MediaGroupingItemViewModel> Members =>
        Model is null ? [] : GroupPageRules.OwnedMembers(Model);
    private IReadOnlyList<SequenceItemViewModel> Sequence =>
        Model?.SequencePlacement is not { } p ? [] :
        p.OrderedItems.Count > 0 ? p.OrderedItems : p.Groups.SelectMany(g => g.Items).DistinctBy(i => i.Id).ToList();

    private Dictionary<string, IReadOnlyList<string>> Facets
    {
        get
        {
            var options = new Dictionary<string, IReadOnlyList<string>>();
            void Add(string key, IEnumerable<string?> source)
            {
                var list = source.OfType<string>().Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
                if (list.Count > 1 || Filters.Values(key).Count > 0)
                {
                    options[key] = list;
                }
            }
            if (OnCredits)
            {
                Add("Role", Credits.Select(c => c.PrimaryRole));
                Add("Season", Credits.SelectMany(c => c.Seasons).Select(s => s.ToString()));
                Add("Episodes", Credits.SelectMany(c => c.EpisodeCoverage ?? []));
            }
            else if (Model?.PrimaryModule.Kind is DetailPrimaryModuleKind.Episodes or DetailPrimaryModuleKind.Sequence)
            {
                Add("Progress", Sequence.Where(x => x.IsOwned).Select(x => Filters.Progress(x.ProgressState, x.ProgressPercent)));
            }
            else
            {
                var members = Members;
                Add("Format", members.Select(x => GroupPageRules.FormatName(x.EntityType)));
                Add("Role", members.SelectMany(x => x.Roles));
                Add("Year", members.Select(x => x.Year));
                Add("Progress", members.Select(x => Filters.Progress(x.ProgressState, x.ProgressPercent)));
            }
            return options;
        }
    }
    private int FilterTotal => OnCredits ? Credits.Count() : Model?.PrimaryModule.Kind is DetailPrimaryModuleKind.Episodes or DetailPrimaryModuleKind.Sequence
        ? Sequence.Count : Members.Count;
    private bool HasFilters => Filterable && (FilterTotal > 12 || Sortable || Facets.Count > 0 || Filters.Count > 0);
    private async Task ChangedFilters()
    {
        Filters.Page = 0;
        if (Sortable && _orderKey is { } key)
        {
            try
            {
                if (Filters.Order == "default")
                {
                    await JS.InvokeVoidAsync("localStorage.removeItem", key);
                }
                else
                {
                    await JS.InvokeVoidAsync("localStorage.setItem", key, Filters.Order);
                }
            }
            catch (JSException) { /* Keep the chosen order in this view. */ }
        }
    }
    private DetailPageViewModel? _formatModel;

    protected override void OnParametersSet()
    {
        if (!ReferenceEquals(_formatModel, Model))
        {
            if (_formatModel?.Id != Model?.Id)
            {
                _filters = _creditFilters = null;
                _orderKey = _sortFor = null;
            }
            _formatModel = Model;
        }

        if (_undoOffer is not null && Model?.Id != _undoModelId)
        {
            _undoOffer = null;
        }

        UpdateEditingCatalog();
        UpdateEditingEligibility();
    }

    /// <summary>The details overlay this page is shown in; null when the page is rendered on its own.</summary>
    [CascadingParameter] public DetailsOverlayState? Overlay { get; set; }

    private bool _disposed;

    public void Dispose()
    {
        _disposed = true;
        Orchestrator.OnLibraryItemsRemoved -= OnLibraryItemsRemoved;
        LiveState.ManualMetadataSavedReceived -= OnManualMetadataSaved;
        Editor.Closed -= OnEditorClosedForLiveRefresh;
        Editor.Changed -= OnEditorChanged;

        // The editor outlives the page. When it is open on this page it goes with it (the leave guards have already asked).
        Editor.Unbind(_binding);
    }

    private bool HasPrimaryModuleAfterNavigation => Model?.PrimaryModule.Kind is not
        (DetailPrimaryModuleKind.None or DetailPrimaryModuleKind.Tracks or DetailPrimaryModuleKind.Chapters);

    private bool ShowPrimaryModuleAfterNavigation =>
        HasPrimaryModuleAfterNavigation
        && CurrentActiveTab == "overview";

    private bool ExtrasBelongUnderEpisodes => Model?.EntityType is DetailEntityType.TvShow or DetailEntityType.TvSeason or DetailEntityType.TvEpisode;

    private IReadOnlyList<TitleLinkDto> VisibleTitleLinks
    {
        get
        {
            if (Model?.EntityType != DetailEntityType.TvShow || Model.SequencePlacement is not { } placement)
            {
                return Model?.TitleLinks ?? [];
            }

            var season = SelectedSeasonId is { } id
                ? placement.Groups.FirstOrDefault(group => group.EntityId == id.ToString("D"))
                : placement.Groups.FirstOrDefault(group => group.Key == placement.CurrentGroupKey)
                    ?? placement.Groups.FirstOrDefault(group => group.OwnedCount > 0);
            if (season is null)
            {
                return Model.TitleLinks;
            }

            // A season can supply its own trailer without losing the show's website.
            return [.. season.TitleLinks, .. Model.TitleLinks.Where(link => !season.TitleLinks.Any(item => item.Kind == link.Kind))];
        }
    }
    private bool ShowExtrasAboveTabs => !DeviceContext.IsTv && !ExtrasBelongUnderEpisodes;

    private bool ShowExtrasUnderEpisodes => !DeviceContext.IsTv && ExtrasBelongUnderEpisodes && CurrentActiveTab == "overview";

    private string DetailStageClass =>
        $"tl-detail-stage{(HasPrimaryModuleAfterNavigation ? " tl-detail-stage--with-primary" : " tl-detail-stage--identity-only")}" +
        $"{(HasPrimaryModuleAfterNavigation ? " tl-detail-stage--primary-after-navigation" : string.Empty)}" +
        $"{(string.IsNullOrWhiteSpace(PresentationCapabilities.StageModifier) ? string.Empty : $" {PresentationCapabilities.StageModifier}")}" +
        $"{(Model?.EntityType == DetailEntityType.Person ? " tl-detail-stage--person" : string.Empty)}";

    private Task SetActiveTabAsync(string key) => ActiveTabChanged.InvokeAsync(key);

    private async Task HandleContainerSelectedAsync(SequenceContainerOptionViewModel option)
    {
        if (Model is null || string.IsNullOrWhiteSpace(option.ContainerId) || !Guid.TryParse(Model.Id, out var id))
        {
            return;
        }

        var updated = await ApiClient.GetDetailPageAsync(Model.EntityType, id, Model.PresentationContext, option.ContainerId, SequenceWindowQuery.Windowed);
        if (updated is not null && IsStillShowing(id))
        {
            Model = updated;
            await ModelRefreshed.InvokeAsync(updated);
        }
    }
}
