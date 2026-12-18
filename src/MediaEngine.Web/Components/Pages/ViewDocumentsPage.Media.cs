using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;

namespace MediaEngine.Web.Components.Pages;

public partial class ViewDocumentsPage
{
    private static readonly IReadOnlyList<AppSelectOption> Sources =
        [new("all", "All"), new("standalone", "Standalone"), new("media", "Media attachments", AppMaterialIcons.Outlined.Movie)];

    private IEnumerable<string> Formats => _items.Select(ViewDocumentPresentation.ExtensionLabel)
        .Concat(_attachments.Select(file => file.Format)).Concat(["PDF", "TXT", "MD", "EPUB"])
        .Distinct(StringComparer.OrdinalIgnoreCase).Order();
    private IEnumerable<string> MediaTags => _attachments.SelectMany(file => file.AutomaticTags.Concat(file.PersonalTags))
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);

    private static string PageLabel(int? count) => count switch
    {
        1 => " · 1 page",
        > 1 => $" · {count} pages",
        _ => ""
    };

    private string _source = "all";
    private string _mediaType = "";
    private string _role = "";
    private string _mediaTag = "";
    private string _format = "";
    private string _availability = "";
    private bool _attachmentError;
    private int _shown = PageSize;
    private IReadOnlyList<MediaDocumentDto> _attachments = [];
    private readonly HashSet<Guid> _brokenPreviews = [];
    private MediaDocumentDto? _details;
    private string _newTag = "";
    private bool _savingTag;
    private bool _tagError;
    private bool _tagsChanged;

    private async Task CloseDetailsAsync()
    {
        _details = null;
        if (_tagsChanged && !string.IsNullOrWhiteSpace(_search))
        {
            await LoadAsync();
        }

        _tagsChanged = false;
    }

    private bool CanShowMedia => Workspace.ScopeKind is ViewScopeKind.Mine or ViewScopeKind.Shared
        && !_filter.InboxOnly && !_filter.TrashOnly && !_filter.SavedViewId.HasValue
        && _filter.CorrespondentIds.Count == 0 && _filter.DocumentTypeIds.Count == 0 && _filter.Fields.Count == 0
        && _filter.AddedBy.Count == 0 && _folder is null;
    private bool MediaOnly => CanShowMedia && _source == "media";
    private bool HasExtraFilters => _format.Length > 0 || _availability.Length > 0 || MediaOnly;

    private sealed record DocumentRow(LocalAssetDto? Local, MediaDocumentDto? Attachment)
    {
        public string Title => Attachment?.Title ?? ViewDocumentPresentation.DisplayTitle(Local!);
        public DateTimeOffset Added => Attachment?.Added ?? Local!.CreatedAt;
        public DateTimeOffset Date => Attachment?.Added ?? ViewDocumentPresentation.DocumentDate(Local!);
        public DateOnly DocumentDay => Local?.DocumentInfo?.DocumentDate ?? DateOnly.FromDateTime(Date.UtcDateTime);
        public string Format => Attachment?.Format ?? ViewDocumentPresentation.ExtensionLabel(Local!);
        public bool Missing => Attachment?.Missing ?? Local!.FileMissing;
    }

    private IEnumerable<MediaDocumentDto> MatchingAttachments()
    {
        if (!CanShowMedia || _source == "standalone")
        {
            yield break;
        }

        var dates = _filter.ToDto();
        var required = _filter.TagIds.Select(id => _catalogue?.Tags.FirstOrDefault(tag => tag.Id == id)?.Name).ToArray();
        foreach (var file in _attachments)
        {
            var day = DateOnly.FromDateTime(file.Added.UtcDateTime);
            if (day < dates?.DateFrom || day > dates?.DateTo)
            {
                continue;
            }

            if (_mediaType.Length > 0 && file.MediaType != _mediaType || _role.Length > 0 && file.Role != _role)
            {
                continue;
            }

            var tags = file.AutomaticTags.Concat(file.PersonalTags);
            if (_mediaTag.Length > 0 && !tags.Contains(_mediaTag, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (required.Length == 0 || required.Any(name => name is not null && tags.Contains(name, StringComparer.OrdinalIgnoreCase)))
            {
                yield return file;
            }
        }
    }

    private IEnumerable<DocumentRow> DocumentsIterator()
    {
        var local = _items.Select(item => new DocumentRow(item, null));
        if (!CanShowMedia)
        {
            foreach (var row in local)
            {
                yield return row;
            }

            yield break;
        }
        var documents = local.Concat(MatchingAttachments().Select(file => new DocumentRow(null, file)));
        var sorted = _filter.Sort switch
        {
            ViewDocumentSorts.DocumentType => documents.OrderBy(row => row.Local?.DocumentInfo?.DocumentType is null)
                .ThenBy(row => row.Local?.DocumentInfo?.DocumentType?.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase),
            ViewDocumentSorts.DocumentTypeDescending => documents.OrderBy(row => row.Local?.DocumentInfo?.DocumentType is null)
                .ThenByDescending(row => row.Local?.DocumentInfo?.DocumentType?.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase),
            ViewDocumentSorts.TitleDescending => documents.OrderByDescending(row => row.Title, StringComparer.OrdinalIgnoreCase),
            ViewDocumentSorts.OldestAdded => documents.OrderBy(row => row.Added),
            ViewDocumentSorts.OldestDocument => documents.OrderBy(row => row.DocumentDay),
            ViewDocumentSorts.CorrespondentDescending => documents.OrderBy(row => row.Local?.DocumentInfo?.Correspondent is null)
                .ThenByDescending(row => row.Local?.DocumentInfo?.Correspondent?.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase),
            ViewDocumentSorts.Title => documents.OrderBy(row => row.Title, StringComparer.OrdinalIgnoreCase),
            ViewDocumentSorts.Added => documents.OrderByDescending(row => row.Added),
            ViewDocumentSorts.DocumentDate => documents.OrderByDescending(row => row.DocumentDay),
            ViewDocumentSorts.Correspondent => documents.OrderBy(row => row.Local?.DocumentInfo?.Correspondent is null)
                .ThenBy(row => row.Local?.DocumentInfo?.Correspondent?.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Title, StringComparer.OrdinalIgnoreCase),
            _ => documents.OrderByDescending(row => row.Date)
        };

        // Hold back attachments beyond the local cursor until that part of the timeline has loaded.
        foreach (var row in sorted)
        {
            if (MatchesFacets(row))
            {
                yield return row;
            }

            if (!MediaOnly && _page?.HasMore == true && row.Local is not null && row.Local.Id == _items[^1].Id)
            {
                yield break;
            }
        }
    }

    private List<LocalAssetDto> FilteredItems => !CanShowMedia || (_format.Length == 0 && _availability.Length == 0)
        ? _items
        : _items.Where(item => MatchesFacets(new(item, null))).ToList();

    private bool MatchesFacets(DocumentRow row) =>
        (_format.Length == 0 || row.Format.Equals(_format, StringComparison.OrdinalIgnoreCase))
        && (_availability.Length == 0 || row.Missing == (_availability == "missing"));

    private void SetFacet(ref string facet, string? value)
    {
        _preview = null;
        facet = value ?? "";
        _selected.Clear();
        _selectionAnchor = null;
        _shown = PageSize;
    }

    private async Task ChangeSourceAsync(string value)
    {
        _source = value;
        _selectMode = false;
        _mediaType = _role = _mediaTag = "";
        await LoadAsync();
    }

    private void ResetSources()
    {
        _source = "all";
        _mediaType = _role = _mediaTag = _format = _availability = "";
        _shown = PageSize;
    }

    private async Task MoreDocumentsAsync()
    {
        if (DocumentsIterator().Skip(_shown).Any())
        {
            _shown += PageSize;
        }
        else
        {
            await LoadMoreAsync();
            _shown += PageSize;
        }
    }

    private void ShowDetails(MediaDocumentDto document)
    {
        _details = document;
        _newTag = "";
        _tagError = false;
    }

    private async Task ChangeTagAsync(string name, bool present)
    {
        if (_details is not { } document || _savingTag || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        _savingTag = true;
        var version = _loadVersion;
        try
        {
            var updated = await ApiClient.SetMediaDocumentTagAsync(Workspace.ScopeKind, document.ExtraId, new(name.Trim(), present));
            if (version != _loadVersion)
            {
                return;
            }

            _tagError = !updated;
            if (!updated)
            {
                return;
            }

            _tagsChanged = true;
            var tags = document.PersonalTags.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (present)
            {
                tags.Add(name.Trim());
            }
            else
            {
                tags.Remove(name);
            }

            var changed = document with { PersonalTags = tags.Order(StringComparer.OrdinalIgnoreCase).ToArray() };
            _attachments = _attachments.Select(item => item.ExtraId == document.ExtraId ? changed : item).ToArray();
            if (!present && !MediaTags.Contains(_mediaTag, StringComparer.OrdinalIgnoreCase))
            {
                _mediaTag = "";
            }

            if (_details?.ExtraId == document.ExtraId)
            {
                ShowDetails(changed);
            }
        }
        finally
        {
            _savingTag = false;
        }
    }
}
