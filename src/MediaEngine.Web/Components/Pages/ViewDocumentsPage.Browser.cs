using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Web.Models.ViewDTOs;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Components.Pages;

public partial class ViewDocumentsPage
{
    private sealed record Column(string Key, string Label, int Width, string? First = null, string? Reverse = null);
    private static readonly Column[] Columns =
    [
        new("who", "Common_Correspondent", 150, ViewDocumentSorts.Correspondent, ViewDocumentSorts.CorrespondentDescending),
        new("type", "Common_DocumentType", 116, ViewDocumentSorts.DocumentType, ViewDocumentSorts.DocumentTypeDescending),
        new("date", "Common_DocumentDate", 140, ViewDocumentSorts.DocumentDate, ViewDocumentSorts.OldestDocument),
        new("added", "ViewDocumentFilterRail_DateAdded", 120, ViewDocumentSorts.Added, ViewDocumentSorts.OldestAdded),
        new("format", "ViewDocumentsPage_Format", 92),
        new("tags", "Common_Tags", 140),
    ];
    private static readonly Column TitleColumn = new("title", "Common_Title", 0, ViewDocumentSorts.Title, ViewDocumentSorts.TitleDescending);
    private static readonly Column PreviewColumn = new("preview", "ViewDocumentsPage_Preview", 320);
    private sealed record Presentation(bool List, bool Compact, string? Sort, string[] Visible, Dictionary<string, int> Widths);
    private HashSet<string> _visible = ["who", "type", "date"];
    private readonly Dictionary<string, int> _widths = [];
    private IEnumerable<Column> VisibleColumns => Columns.Where(c => _visible.Contains(c.Key));
    private bool _compact, _columnsOpen, _similarOpen, _disposed;
    private LocalAssetDto? _preview;
    private Guid? _returnId;
    private int _returnIndex;
    private ElementReference _browser;
    private DotNetObjectReference<ViewDocumentsPage>? _receiver;
    private IJSObjectReference? _browserJs, _wiring;
    private int Width(Column column) => _widths.GetValueOrDefault(column.Key, column.Width);
    private string Sizes => string.Join(",", VisibleColumns.Append(PreviewColumn).Select(c => $"{c.Key}:{Width(c)}"));
    private static string ColumnValue(Column column, LocalAssetDto item) => column.Key switch
    {
        "who" => item.DocumentInfo?.Correspondent?.Name ?? "—",
        "type" => item.DocumentInfo?.DocumentType?.Name ?? "—",
        "date" => (ViewDocumentPresentation.UsesAddedDate(item) ? "Added " : "") + ViewDocumentPresentation.DateLabel(item),
        "added" => item.CreatedAt.LocalDateTime.ToString("d MMM yyyy"),
        "format" => ViewDocumentPresentation.ExtensionLabel(item),
        "tags" => string.Join(", ", item.DocumentInfo?.Tags?.Select(t => t.Name) ?? item.Tags),
        _ => ""
    };

    private string? Direction(Column c)
    {
        if (c.First is null || (_filter.Sort != c.First && _filter.Sort != c.Reverse))
        {
            return null;
        }

        var date = c == Columns[2] || c == Columns[3];
        return date == (_filter.Sort == c.First) ? "descending" : "ascending";
    }

    private async Task OrderAsync(Column column)
    {
        _filter.Sort = _filter.Sort == column.First ? column.Reverse : column.First;
        await SortChangedAsync(_filter.Sort);
        await LoadAsync();
    }

    private void ToggleColumn(string key)
    {
        if (!_visible.Add(key))
        {
            _visible.Remove(key);
        }
    }

    [JSInvokable]
    public void SaveWidth(string key, int value)
    {
        if (key == "preview")
        {
            _widths[key] = Math.Clamp(value, 260, 520);
        }
        else if (Columns.Any(c => c.Key == key))
        {
            _widths[key] = Math.Clamp(value, 76, 260);
        }

        StateHasChanged();
    }

    private async Task LayoutAsync(Guid id, string action)
    {
        if (_browserJs is null || !_profileId.HasValue || !CanUseSavedViews)
        {
            return;
        }

        var key = $"tuvima.documents.{_profileId:N}.{id:N}";
        var generation = Workspace.Generation;
        try
        {
            if (action == "delete")
            {
                await _browserJs.InvokeVoidAsync("layout", key, null);
            }
            else if (action == "save")
            {
                await _browserJs.InvokeVoidAsync("layout", key, new Presentation(_list, _compact, _filter.Sort, [.. _visible], _widths));
            }
            else if (await _browserJs.InvokeAsync<Presentation?>("layout", key) is { Visible: not null, Widths: not null } saved
                && generation == Workspace.Generation && _filter.SavedViewId == id)
            {
                _list = saved.List;
                _compact = saved.Compact;
                _visible = Columns.Select(c => c.Key).Intersect(saved.Visible).ToHashSet();
                _widths.Clear();
                foreach (var (name, width) in saved.Widths)
                {
                    SaveWidth(name, width);
                }

                _filter.Sort = saved.Sort is not null && ViewDocumentSorts.All.Contains(saved.Sort) ? saved.Sort : null;
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or System.Text.Json.JsonException) { }
    }

    private bool _attaching;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (_browserJs is null && !_attaching && _browser.Context is not null)
            {
                // Several loads can finish while the module import is in flight.
                _attaching = true;
                try
                {
                    _browserJs = await Js.InvokeAsync<IJSObjectReference>("import", "./js/document-browser.js");
                    if (_browserJs is null || _disposed)
                    {
                        return;
                    }

                    _receiver = DotNetObjectReference.Create(this);
                    _wiring = await _browserJs.InvokeAsync<IJSObjectReference>("attach", _browser, _receiver);
                }
                finally
                {
                    _attaching = false;
                    if (_disposed)
                    {
                        await ReleaseBrowserAsync();
                    }
                }
            }
            if (_browserJs is not null && _returnId is { } id)
            {
                _returnId = null;
                await _browserJs.InvokeVoidAsync("restore", _browser, id, _returnIndex);
            }
        }
        catch (JSDisconnectedException) { }
    }

    private async Task ReleaseBrowserAsync()
    {
        if (_attaching)
        {
            return;
        }

        try
        {
            if (_wiring is not null)
            {
                await _wiring.InvokeVoidAsync("dispose");
                await _wiring.DisposeAsync();
            }
            if (_browserJs is not null)
            {
                await _browserJs.DisposeAsync();
            }
        }
        catch (JSDisconnectedException) { }
        finally { _receiver?.Dispose(); }
    }
}
