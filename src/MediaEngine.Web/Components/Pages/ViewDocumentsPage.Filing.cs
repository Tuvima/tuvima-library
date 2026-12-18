using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Editing;

namespace MediaEngine.Web.Components.Pages;

public partial class ViewDocumentsPage
{
    private bool _filingOpen;
    private readonly List<ViewDocumentBulkRequest> _retry = [];
    private readonly List<ViewDocumentBulkResultDto> _outcomes = [];
    private Dictionary<Guid, string> _filingNames = [];

    private void ClearReport()
    {
        _bulkReport = null;
        _retry.Clear();
        _outcomes.Clear();
        _filingNames.Clear();
    }

    private string ActionName(string operation) => operation switch
    {
        ViewDocumentBulkOperations.AddTags => L["DocFile_Add"],
        ViewDocumentBulkOperations.RemoveTags => L["DocFile_Remove"],
        ViewDocumentBulkOperations.SetCorrespondent => L["Common_Correspondent"],
        ViewDocumentBulkOperations.SetDocumentType => L["Common_DocumentType"],
        ViewDocumentBulkOperations.SetDocumentDate => L["Common_DocumentDate"],
        ViewDocumentBulkOperations.MarkFiled => L["DocFile_Mark"],
        ViewDocumentBulkOperations.Restore => L["DocFile_Restore"],
        _ => L["DocFile_Trash"]
    };

    private async Task FileTogetherAsync(IReadOnlyList<ViewDocumentBulkRequest> changes)
    {
        if (_bulkBusy || !CanSelect || !EditorHost.CanEdit || changes.Count == 0)
        {
            return;
        }

        _filingOpen = false;
        _filingNames = _items.Where(i => _selected.Contains(i.Id)).ToDictionary(i => i.Id, ViewDocumentPresentation.DisplayTitle);
        await ApplyOperationsAsync(changes);
    }

    private async Task ApplyOperationsAsync(IReadOnlyList<ViewDocumentBulkRequest> changes)
    {
        if (_bulkBusy || !CanSelect || changes.Count == 0)
        {
            return;
        }

        var generation = Workspace.Generation;
        _bulkBusy = true;
        _retry.Clear();
        _outcomes.Clear();
        _bulkReport = null;
        try
        {
            var blocked = new HashSet<Guid>();
            foreach (var change in changes)
            {
                var results = new List<ViewDocumentBulkItemResultDto>();
                // Only leave the Inbox after this document's requested changes succeeded.
                var filing = change.Operation == ViewDocumentBulkOperations.MarkFiled;
                if (filing)
                {
                    foreach (var id in change.ItemIds.Where(blocked.Contains))
                    {
                        results.Add(new(id, ViewDocumentBulkStatuses.Failed, L["DocFile_Deferred"].Value));
                    }
                }
                foreach (var batch in change.ItemIds.Where(id => !filing || !blocked.Contains(id)).Chunk(ViewDocumentBulkOperations.MaximumItems))
                {
                    if (_disposed || generation != Workspace.Generation)
                    {
                        return;
                    }

                    var result = await ApiClient.BulkEditViewDocumentsAsync(change with { ItemIds = batch });
                    if (_disposed || generation != Workspace.Generation)
                    {
                        return;
                    }

                    var returned = result.Success ? result.Value?.Items.ToLookup(i => i.ItemId) : null;
                    foreach (var id in batch)
                    {
                        results.Add(returned?[id].FirstOrDefault() ?? new(id, ViewDocumentBulkStatuses.Failed,
                            result.Error ?? L["DocFile_Unconfirmed"].Value));
                    }
                }

                var failed = results.Where(i => i.Status == ViewDocumentBulkStatuses.Failed).Select(i => i.ItemId).ToList();
                blocked.UnionWith(failed);
                if (failed.Count > 0)
                {
                    _retry.Add(change with { ItemIds = failed });
                }

                if (change.Operation == ViewDocumentBulkOperations.Restore)
                {
                    Workspace.ClearTrashFailures(results.Where(i => i.Status == ViewDocumentBulkStatuses.Done).Select(i => i.ItemId));
                    _trashVersion++;
                }

                _outcomes.Add(new(change.Operation, results.Count,
                    results.Count(i => i.Status == ViewDocumentBulkStatuses.Done),
                    results.Count(i => i.Status == ViewDocumentBulkStatuses.Skipped), failed.Count, results));
            }

            _bulkReport = _outcomes[0];
            _selectMode = false;
            await Task.WhenAll(LoadAsync(), LoadCatalogueAsync(), LoadInboxCountAsync(), Workspace.RefreshDocumentInboxAsync());
        }
        finally
        {
            _bulkBusy = false;
        }
    }

    private async Task RetryFailedAsync()
    {
        if (!CanSelect || _bulkBusy || _retry.Count == 0)
        {
            return;
        }

        var generation = Workspace.Generation;
        var changes = _retry.ToArray();
        if (changes.Any(c => c.Operation == ViewDocumentBulkOperations.MoveToTrash)
            && (!EditorHost.CanEdit || !await ViewTrashConfirmation.AskTrashAsync(DialogService, changes[0].ItemIds.Count)))
        {
            return;
        }

        if (generation == Workspace.Generation && !_disposed)
        {
            await ApplyOperationsAsync(changes);
        }
    }
}
