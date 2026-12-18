using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Web.Resources;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Services.Editing;

/// <summary>What one drop or "Add media" pick came to: the items now in the library, files already there, and files turned away.</summary>
public sealed record ViewDropResult(
    IReadOnlyList<Guid> ItemIds,
    int Added,
    int Duplicates,
    IReadOnlyList<ViewDropRejection> Rejected,
    IReadOnlyList<string> Failed);

/// <summary>A file View did not take, with the plain-English reason ("It is a document.").</summary>
public sealed record ViewDropRejection(string FileName, string Reason);

/// <summary>
/// Adds the photos and videos dropped on a View page (spec view-section D9). Files that are not photos or videos are turned away before
/// anything is sent, valid files in the same drop still upload one after another, and progress ("Uploading 2 of 5") shows on the slim
/// ribbon, never in a toast. The Engine still checks every file it receives.
/// </summary>
public sealed partial class ViewDropUploader(IEngineApiClient api, ViewRibbonState ribbon, IStringLocalizer<SharedStrings> L, UIOrchestratorService? profiles = null) : IDisposable
{
    private const long MaxFileBytes = 4L * 1024 * 1024 * 1024;

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".avif", ".bmp", ".tif", ".tiff", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".orf", ".rw2",
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".webm", ".3gp", ".mts", ".m2ts", ".mpg", ".mpeg", ".wmv",
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf", ".odt", ".ods", ".csv", ".md",
    };

    public static bool IsPhotoOrVideo(string fileName) =>
        PhotoExtensions.Contains(Path.GetExtension(fileName)) || VideoExtensions.Contains(Path.GetExtension(fileName));

    public static bool IsPicture(string fileName) => PhotoExtensions.Contains(Path.GetExtension(fileName));

    public static bool IsDocument(string fileName) => DocumentExtensions.Contains(Path.GetExtension(fileName));

    private string RejectionReason(string fileName) =>
        IsDocument(fileName) ? L["ViewDrop_Document"].Value : L["ViewDrop_Unsupported"].Value;

    public sealed record Pick(IReadOnlyList<IBrowserFile> Files, IJSObjectReference? Handles = null) : IAsyncDisposable
    {
        public static async Task<Pick> CaptureAsync(IJSRuntime js, InputFile input, InputFileChangeEventArgs args)
        {
            var files = args.GetMultipleFiles(200);
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./js/view-dropzone.js");
            return new(files, await module.InvokeAsync<IJSObjectReference>("retain", input.Element));
        }

        internal async ValueTask NotifyAsync(string method)
        {
            if (Handles is null)
            {
                return;
            }

            try { await Handles.InvokeVoidAsync(method); }
            catch (Exception ex) when (ex is JSDisconnectedException or JSException or OperationCanceledException or ObjectDisposedException) { }
        }

        public async ValueTask DisposeAsync()
        {
            if (Handles is null)
            {
                return;
            }

            try { await Handles.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }

    public sealed class Entry(IBrowserFile file, int index)
    {
        public IBrowserFile File { get; } = file;
        public int Index { get; } = index;
        public long Offset { get; internal set; }
        public bool Resumable { get; internal set; }
        public bool Checking => Resumable && Digest is null;
        public bool Filing => Resumable && Offset == File.Size;
        public bool Active => Transfer is { IsCancellationRequested: false };
        internal string? Digest { get; set; }
        internal Guid? SessionId { get; set; }
        public string? Error { get; internal set; }
        public bool Cancelled { get; internal set; }
        public bool Finished { get; internal set; }
        public bool Duplicate { get; internal set; }
        public Guid? ItemId { get; internal set; }
        internal CancellationTokenSource? Transfer { get; set; }
    }

    private Pick? _pick;
    private Guid? _profile;
    private ViewGalleryDto? _gallery;
    private bool _documents;
    private CancellationTokenSource? _run;
    private int _generation;
    public bool Offline { get; private set; }
    public bool Running => _run is not null;
    private readonly HashSet<Guid> _pending = [];
    public bool MembershipPending => _pending.Count > 0;
    public string? Destination => _gallery?.Name;
    public IReadOnlyList<Entry> Entries { get; private set; } = [];
    public bool CanRetry => !Running && (MembershipPending || Entries.Any(e => !e.Finished && !e.Cancelled));
    public event Action? Changed;
    // Chunk acknowledgements only update the report. Re-rendering the timeline for each would stall large uploads.
    public event Action? Progress;
    public event Action<Guid?>? Completed;

    public void Cancel(Entry entry)
    {
        if (entry.Cancelled || entry.Finished || entry.Filing || !Entries.Contains(entry))
        {
            return;
        }

        entry.Cancelled = true;
        entry.Error = null;
        entry.Transfer?.Cancel();
        if (entry.Checking)
        {
            _ = _pick?.NotifyAsync("stop");
        }
        if (entry.SessionId is { } id)
        {
            _ = api.CancelViewTransferAsync(id, CancellationToken.None);
        }
        if (!Running && !CanRetry && _pick is { } pick)
        {
            _pick = null;
            _ = ReleaseAsync(pick);
        }
        if (!Running)
        {
            RecordHistory();
        }
        Changed?.Invoke();
    }

    public async Task CheckAccessAsync()
    {
        if (Entries.Count == 0 && _history.Count == 0)
        {
            return;
        }

        var generation = _generation;
        var scopes = await api.GetViewScopesAsync();
        // An unreachable Engine is not a revocation. Each transfer still requires authorization.
        if (generation != _generation || scopes is null)
        {
            return;
        }

        if (_history.RemoveAll(batch => (batch.Documents && !scopes.CanViewDocuments)
            || batch.Files.Any(file => (IsPicture(file.Name) && !scopes.CanViewPhotos)
                || (VideoExtensions.Contains(Path.GetExtension(file.Name)) && !scopes.CanViewPersonalVideos))) > 0)
        {
            Changed?.Invoke();
        }

        if ((_documents && !scopes.CanViewDocuments) || Entries.Any(e =>
            (IsPicture(e.File.Name) && !scopes.CanViewPhotos) ||
            (VideoExtensions.Contains(Path.GetExtension(e.File.Name)) && !scopes.CanViewPersonalVideos)))
        {
            Clear();
        }
    }

    // A JS stream request in flight can otherwise block until the interop timeout.
    // Keep the browser handles and completed IDs with this circuit for explicit retry.
    public void Disconnect()
    {
        Offline = true;
        Pause();
    }

    public void Pause()
    {
        if (_run is { } active)
        {
            // JS stream disposal may still be waiting for the disconnected browser.
            // Detach this run before cancellation, so its cleanup cannot touch a retry.
            _generation++;
            _run = null;
            active.Cancel();
            RecordHistory();
            _ = _pick?.NotifyAsync("stop");
            ribbon.Clear();
            Changed?.Invoke();
        }
    }

    private static async Task ReleaseAsync(Pick pick)
    {
        await pick.NotifyAsync("forgetReminder");
        await pick.DisposeAsync();
    }

    public void Clear()
    {
        _history.Clear();
        if (profiles is not null)
        {
            profiles.OnProfileChanged -= Clear;
        }
        ClearBatch();
    }

    public void ClearBatch()
    {
        _generation++;
        _run?.Cancel();
        _run = null;
        if (_pick is { } pick)
        {
            _ = pick.NotifyAsync("stop");
            _ = pick.DisposeAsync();
        }

        _pick = null;
        Entries = [];
        _gallery = null;
        _profile = null;
        _pending.Clear();

        ribbon.Clear();
        Changed?.Invoke();
    }

    public void Dispose() => Clear();

    public Task<ViewDropResult> UploadAsync(IReadOnlyList<IBrowserFile> files, CancellationToken ct = default, Func<string, bool>? accepts = null) =>
        UploadAsync(new Pick(files), accepts, ct: ct, report: false);

    public async Task<ViewDropResult> UploadAsync(Pick pick, Func<string, bool>? accepts = null, ViewGalleryDto? gallery = null,
        bool documents = false, bool skipPictures = false, CancellationToken ct = default, bool report = true)
    {
        if (Running || CanRetry || pick.Files.Count is 0 or > 200)
        {
            await pick.DisposeAsync();
            return new([], 0, 0, [], [pick.Files.Count > 200 ? L["ViewDrop_TooMany", 200] : L["ViewDrop_Busy"]]);
        }
        ClearBatch();
        _historyEntryId++;
        _started = DateTimeOffset.UtcNow;
        if (profiles is not null)
        {
            profiles.OnProfileChanged -= Clear;
            profiles.OnProfileChanged += Clear;
        }

        _gallery = gallery;
        _documents = documents;
        _pick = pick;
        accepts ??= IsPhotoOrVideo;
        Entries = pick.Files.Select((file, index) =>
        {
            var entry = new Entry(file, index);
            if (skipPictures && IsPicture(file.Name))
            {
                entry.Cancelled = true;
            }
            else if (!accepts(file.Name) || file.Size is <= 0 or > MaxFileBytes)
            {
                entry.Error = file.Size is <= 0 or > MaxFileBytes ? L["ViewDrop_Size"].Value : RejectionReason(file.Name);
                entry.Finished = true;
            }
            return entry;
        }).ToArray();
        return await RunAsync(ct, report);
    }

    public async Task RetryAsync()
    {
        if (CanRetry)
        {
            await RunAsync(default);
        }
    }

    private async Task<ViewDropResult> RunAsync(CancellationToken ct, bool report = true)
    {
        var generation = _generation;
        var pick = _pick!;
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Offline = false;
        _run = run;
        var token = run.Token;
        Changed?.Invoke();
        try
        {
            var active = profiles is null ? null : (await profiles.GetActiveProfileAsync(token))?.Id;
            token.ThrowIfCancellationRequested();
            _profile ??= active;
            if (profiles is not null && (active is null || active != _profile || (_gallery is not null && _gallery.OwnerProfileId != active)))
            {
                Clear();
                token.ThrowIfCancellationRequested();
            }

            foreach (var entry in Entries.Where(e => !e.Finished && !e.Cancelled))
            {
                token.ThrowIfCancellationRequested();
                using var transfer = CancellationTokenSource.CreateLinkedTokenSource(token);
                entry.Transfer = transfer;
                entry.Error = null;
                var file = entry.File;
                ribbon.ShowProgress(L["ViewDrop_Uploading", entry.Index + 1, Entries.Count, file.Name].Value, entry.Index, Entries.Count);
                try
                {
                    var transferToken = transfer.Token;
                    var result = await UploadFileAsync(pick, entry, transferToken);
                    transferToken.ThrowIfCancellationRequested();
                    if (!result.Success || result.Upload is null)
                    {
                        entry.Error = result.ErrorMessage ?? L["ViewDrop_Stopped"].Value;
                    }
                    else
                    {
                        entry.Duplicate = result.Upload.Outcome == "duplicate";
                        entry.ItemId = result.Upload.ItemId == Guid.Empty ? null : result.Upload.ItemId;
                        entry.Finished = true;
                        if (_gallery is not null && entry.ItemId is { } id)
                        {
                            _pending.Add(id);
                        }

                        if (pick.Handles is not null)
                        {
                            await pick.Handles.InvokeVoidAsync("release", entry.Index);
                        }
                    }
                }
                catch (OperationCanceledException) when (entry.Cancelled) { }
                catch (Exception ex) when (ex is IOException or JSException or JSDisconnectedException or HttpRequestException or TimeoutException or OperationCanceledException)
                {
                    if (generation == _generation && !entry.Finished)
                    {
                        Offline = ex is JSDisconnectedException or HttpRequestException { StatusCode: null };
                        // A lost browser File cannot be reopened. Unblock Add media so the same file can be
                        // selected again. The idempotent open verifies its digest before reusing partial bytes.
                        entry.Finished = entry.Resumable && !Offline && ex is JSException;
                        entry.Error = L[Offline ? "ViewDrop_Offline" : entry.Finished ? "ViewDrop_Reselect" : "ViewDrop_Stopped"].Value;
                    }

                    if (Offline)
                    {
                        break;
                    }
                }
                finally
                {
                    if (entry.Transfer == transfer)
                    {
                        entry.Transfer = null;
                        Changed?.Invoke();
                    }
                }
            }

            token.ThrowIfCancellationRequested();
            var ids = Entries.Where(e => e.ItemId.HasValue).Select(e => e.ItemId!.Value).Distinct().ToList();
            var resultBatch = new ViewDropResult(ids, Entries.Count(e => e.Finished && !e.Duplicate && e.Error is null),
                Entries.Count(e => e.Duplicate), Entries.Where(e => e.Finished && e.Error is not null)
                    .Select(e => new ViewDropRejection(e.File.Name, e.Error!)).ToList(),
                Entries.Where(e => !e.Finished).Select(e => $"{e.File.Name}: {e.Error ?? L["ViewDrop_Stopped"].Value}").ToList());
            if (_gallery is { } destination && MembershipPending)
            {
                var response = await api.AddViewGalleryItemsAsync(destination.Id, _pending.ToArray(), token);
                token.ThrowIfCancellationRequested();
                if (response is not null)
                {
                    _pending.Clear();
                    resultBatch = resultBatch with { Added = response.Added };
                }
            }
            if (report)
            {
                Report(resultBatch, MembershipPending ? null : Destination, _documents ? "ViewDrop_NotAddedToDocuments" : "ViewDrop_NotAdded");
            }

            if (ids.Count > 0)
            {
                Completed?.Invoke(_gallery?.Id);
            }

            return resultBatch;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new([], 0, 0, [], [L["ViewDrop_Stopped"].Value]);
        }
        finally
        {
            if (generation == _generation)
            {
                _run = null;
                RecordHistory();
                Changed?.Invoke();
                if (!CanRetry) { _pick = null; await ReleaseAsync(pick); }
            }
        }
    }

    /// <summary>Says on the ribbon what a drop came to. A rejected or failed file shows as an error, and valid files in the same drop are still reported.</summary>
    public void Report(ViewDropResult result, string? destination = null, string notAddedKey = "ViewDrop_NotAdded")
    {
        var parts = new List<string>();
        if (result.Added > 0)
        {
            parts.Add(destination is null
                ? result.Added == 1 ? L["ViewDrop_AddedOne"].Value : L["ViewDrop_AddedMany", result.Added].Value
                : L["ViewDrop_AddedToGallery", result.Added, destination].Value);
        }

        if (result.Duplicates > 0)
        {
            parts.Add(L["ViewDrop_AlreadyThere", result.Duplicates].Value);
        }

        var problems = new List<string>();
        foreach (var rejection in result.Rejected.Take(2))
        {
            problems.Add(L[notAddedKey, rejection.FileName, rejection.Reason].Value);
        }

        problems.AddRange(result.Failed.Take(2));
        var more = result.Rejected.Count + result.Failed.Count - problems.Count;
        if (more > 0)
        {
            problems.Add($"+{more}");
        }

        ribbon.Show(string.Join(" ", parts.Concat(problems)), isError: problems.Count > 0);
    }
}
