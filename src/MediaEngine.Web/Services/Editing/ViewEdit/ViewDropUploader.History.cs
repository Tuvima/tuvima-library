namespace MediaEngine.Web.Services.Editing;

public sealed partial class ViewDropUploader
{
    // Keep only display data for this circuit. Browser handles and retry credentials belong to the live pick.
    public sealed record FileOutcome(string Name, bool Added, bool Duplicate, bool Cancelled, string? Error);
    public sealed record UploadBatch(int Id, DateTimeOffset Started, string? Gallery, bool Documents,
        bool MembershipPending, IReadOnlyList<FileOutcome> Files)
    {
        public int Added => Files.Count(f => f.Added);
        public int Duplicates => Files.Count(f => f.Duplicate);
        public int Cancelled => Files.Count(f => f.Cancelled);
        public int Failed => Files.Count - Added - Duplicates - Cancelled;
    }

    private readonly List<UploadBatch> _history = [];
    private int _historyEntryId;
    private DateTimeOffset _started;
    public IReadOnlyList<UploadBatch> History => _history;

    public void ClearHistory()
    {
        _history.Clear();
        Changed?.Invoke();
    }

    private void RecordHistory()
    {
        var files = Entries.Select(entry => new FileOutcome(entry.File.Name,
            entry.Finished && !entry.Duplicate && entry.Error is null && !entry.Cancelled,
            entry.Duplicate, entry.Cancelled, entry.Error)).ToArray();
        // A retry updates the same batch, including gallery-only retries.
        _history.RemoveAll(batch => batch.Id == _historyEntryId);
        _history.Insert(0, new(_historyEntryId, _started, Destination, _documents, MembershipPending, files));
        if (_history.Count > 20)
        {
            _history.RemoveAt(20);
        }
    }
}
