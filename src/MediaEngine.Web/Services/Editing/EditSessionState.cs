namespace MediaEngine.Web.Services.Editing;

/// <summary>The tools of the universal editor window (spec D1, D3).</summary>
public enum EditTool
{
    Details,
    Artwork,
    Match,
    Bookmarks,
    History,

    /// <summary>A supporting file's Preview tab (universal editor v5 WP7): the document, picture or clip itself, read where it is.</summary>
    Preview,

    /// <summary>A film's Versions tab (mobile versions spec section 6c): Mobile and the extra versions, with buttons that act at once and never wait for Save changes.</summary>
    Versions,
}

/// <summary>One step of the item trail ("Le Continental > Season 1 > Episode 1").</summary>
/// <param name="ImageUrl">A small picture for the item's row in the trail's dropdown, when the page has one.</param>
public sealed record EditTrailItem(Guid EntityId, string Title, string Kind, string? ImageUrl = null);

/// <summary>
/// The state of one edit session on one page, as four separate pieces on purpose (spec WP2): the active item, the active tool,
/// the view context and the pending changes. Switching item or tool never touches the pending list; only
/// <see cref="Cancel"/> and <see cref="End"/> clear it. It lives on the page, and a deep link never starts one.
/// </summary>
public sealed class EditSessionState
{
    public EditSessionState(PendingEditList pending)
    {
        Pending = pending;
        Pending.Changed += RaiseChanged;
    }

    private readonly Dictionary<Guid, IReadOnlyList<EditTrailItem>> _known = [];

    public PendingEditList Pending { get; }

    public event Action? Changed;

    public bool IsActive { get; private set; }

    /// <summary>The item being edited now.</summary>
    public EditTrailItem? ActiveItem { get; private set; }

    /// <summary>Where the active item sits, outermost first, ending with the active item. Empty when nothing is active.</summary>
    public IReadOnlyList<EditTrailItem> Trail { get; private set; } = [];

    /// <summary>The open tool, or null while the panel is closed (spec "Normal": bar on top, panel closed until a tool is chosen).</summary>
    public EditTool? ActiveTool { get; private set; }

    public bool HasPendingChanges => !Pending.IsEmpty;

    /// <summary>True while an order is being arranged in a header list's Reorder mode and Save order has not staged it yet (editor v6 D23).</summary>
    public bool HasHeldOrder { get; private set; }

    /// <summary>What the editor's leave question asks about: staged changes, or an arranged order not yet staged.</summary>
    public bool HasUnsavedWork => HasPendingChanges || HasHeldOrder;

    /// <summary>The header lists tell the session that a Reorder-mode arrangement is waiting for Save order (or no longer is).</summary>
    public void SetHeldOrder(bool held)
    {
        if (HasHeldOrder == held)
        {
            return;
        }

        HasHeldOrder = held;
        RaiseChanged();
    }

    private HeldVideoOrder? _stashedOrder;

    /// <summary>
    /// A header list that is going away while an order is held (the window crossed 1024 wide, so the header was drawn again in its other arrangement)
    /// leaves the arrangement here; the list that takes its place picks it up, so a half-arranged order is never thrown away without asking. Only kept
    /// while a session is active.
    /// </summary>
    public void StashHeldOrder(HeldVideoOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (IsActive)
        {
            _stashedOrder = order;
        }
    }

    /// <summary>Takes the arrangement a replaced header list left, or null.</summary>
    public HeldVideoOrder? TakeStashedOrder()
    {
        var order = _stashedOrder;
        _stashedOrder = null;
        return order;
    }

    /// <summary>Starts editing at the end of <paramref name="trail"/>. Starting again while active only moves to the new item.</summary>
    public void Begin(IReadOnlyList<EditTrailItem> trail)
    {
        ArgumentNullException.ThrowIfNull(trail);
        if (trail.Count == 0)
        {
            throw new ArgumentException("An edit session needs at least the item being edited.", nameof(trail));
        }

        IsActive = true;
        _stashedOrder = null;
        Trail = trail;
        ActiveItem = trail[^1];
        Remember(trail);
        RaiseChanged();
    }

    /// <summary>Moves to another item (show, season, episode; album, track). Pending changes on every item are kept.</summary>
    public void SwitchItem(IReadOnlyList<EditTrailItem> trail)
    {
        if (!IsActive)
        {
            throw new InvalidOperationException("No edit session is active.");
        }

        ArgumentNullException.ThrowIfNull(trail);
        if (trail.Count == 0)
        {
            throw new ArgumentException("The trail must end with the item being edited.", nameof(trail));
        }

        Trail = trail;
        ActiveItem = trail[^1];
        Remember(trail);
        RaiseChanged();
    }

    /// <summary>Opens a tool, or closes the panel when null. Closing the panel keeps the pending list (spec D22).</summary>
    public void SetTool(EditTool? tool)
    {
        if (!IsActive)
        {
            throw new InvalidOperationException("No edit session is active.");
        }

        ActiveTool = tool;
        RaiseChanged();
    }

    /// <summary>Cancel: closes the editor and throws the pending changes away. Callers ask "Unsaved changes" first when <see cref="HasPendingChanges"/>.</summary>
    public void Cancel()
    {
        Pending.Discard();
        End();
    }

    /// <summary>Ends the session after a successful save (the pending list was already applied).</summary>
    public void End()
    {
        HasHeldOrder = false;
        _stashedOrder = null;
        IsActive = false;
        ActiveItem = null;
        Trail = [];
        _known.Clear();
        ActiveTool = null;
        RaiseChanged();
    }

    /// <summary>The name of an item the session has visited (Review changes names the item on each row), or null when it is not known.</summary>
    public string? ItemName(Guid entityId) =>
        _known.TryGetValue(entityId, out var trail) ? trail[^1].Title : ItemNameFallback?.Invoke(entityId);

    /// <summary>Names an item the session never visited (a ticked episode or song staged from the page's list), so Review changes can still name it.</summary>
    public Func<Guid, string?>? ItemNameFallback { get; set; }

    /// <summary>The trail that ends at an item the session has visited, so Review changes can jump back to it; null when it is not known.</summary>
    public IReadOnlyList<EditTrailItem>? TrailTo(Guid entityId) => _known.GetValueOrDefault(entityId);

    private void Remember(IReadOnlyList<EditTrailItem> trail)
    {
        for (var i = 0; i < trail.Count; i++)
        {
            _known[trail[i].EntityId] = [.. trail.Take(i + 1)];
        }
    }

    private void RaiseChanged() => Changed?.Invoke();
}
