using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.EditSession;

/// <summary>
/// <see cref="IEditSessionService"/> over the kind handlers. Order matters and is the whole point of the class:
/// <list type="number">
/// <item>Every change is checked first. If any check fails nothing is written and every other change says why it was not saved.</item>
/// <item>The data changes (details, identity, relationships, artwork) are written one after another, with identity last because it
/// cannot be undone (a move between Extras and episodes cannot be undone either, so it goes with it), and if one fails the ones already written are undone in reverse order, so the library ends up with all of them or none of them.</item>
/// <item>File moves and renames run last, one at a time. A move on disk cannot be undone like a data change, so a failed move leaves the data
/// saved and is reported by name.</item>
/// </list>
/// After a save, what was saved is announced once per item through the same message every other manual save sends
/// ("MetadataHarvested" from "user_manual"), so other windows, webhooks and plugins hear about it. A check, a save that was put back and a
/// message that cannot be sent change nothing about the save itself.
/// Once writing starts the loop does not watch the request's cancellation token: a caller that gives up mid-save must not leave
/// the library half changed.
/// </summary>
public sealed class EditSessionService(
    IEnumerable<IEditSessionChangeHandler> handlers,
    ILogger<EditSessionService> logger,
    IEventPublisher publisher,
    IEditSessionFileWrites? fileWrites = null,
    IItemCanonicalRepository? items = null) : IEditSessionService
{
    private readonly Dictionary<string, IEditSessionChangeHandler> _handlers =
        handlers.ToDictionary(handler => handler.Kind, StringComparer.Ordinal);

    public async Task<EditSessionResult> RunAsync(
        EditSessionRequest request,
        IReadOnlyDictionary<Guid, string> refusals,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(refusals);

        var pairs = await ReadPairsAsync(request.Changes, ct).ConfigureAwait(false);
        var follows = pairs.FollowingSeriesChanges;
        var checks = await CheckAllAsync(request.Changes, refusals, pairs, ct).ConfigureAwait(false);
        var valid = checks.All(check => check.Reason is null);
        if (request.PreviewOnly || !valid)
        {
            return new EditSessionResult
            {
                PreviewOnly = request.PreviewOnly,
                Valid = valid,
                Changes = checks
                    .Select(check => Result(
                        check.Change,
                        check.Reason is not null ? EditSessionChangeStatuses.Invalid
                            : valid || request.PreviewOnly ? EditSessionChangeStatuses.Ok : EditSessionChangeStatuses.NotApplied,
                        check.Reason ?? (valid || request.PreviewOnly ? null : EditSessionReasons.NotRunBecauseCheckFailed)))
                    .ToList(),
            };
        }

        var applied = await ApplyAsync(request.Changes, follows, ct).ConfigureAwait(false);
        await QueueFilesAsync(request, applied).ConfigureAwait(false);
        await AnnounceAsync(request, applied).ConfigureAwait(false);
        return applied;
    }

    // One message per item whose change was really saved (a change that was put back, or never ran, is not saved). The message names the
    // fields of a details change and the kind of every other change. A thing added to a Universe is the Universe's own, not a title's.
    private async Task AnnounceAsync(EditSessionRequest request, EditSessionResult applied)
    {
        var saved = applied.Changes.Where(result => result.Status == EditSessionChangeStatuses.Ok).Select(result => result.Id).ToHashSet(StringComparer.Ordinal);
        var fieldsByItem = new Dictionary<Guid, List<string>>();
        foreach (var change in request.Changes.Where(change => saved.Contains(change.Id) && change.Kind != EditSessionChangeKinds.ThingAdd))
        {
            if (!fieldsByItem.TryGetValue(change.EntityId, out var fields))
            {
                fieldsByItem[change.EntityId] = fields = [];
            }

            foreach (var name in change.Kind == EditSessionChangeKinds.Details && change.Fields.Count > 0 ? change.Fields.Select(field => field.Key) : [change.Kind])
            {
                if (!fields.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    fields.Add(name);
                }
            }
        }

        foreach (var (itemId, fields) in fieldsByItem)
        {
            try
            {
                await publisher.PublishAsync(
                    SignalREvents.MetadataHarvested,
                    new MetadataHarvestedEvent(itemId, MetadataHarvestedEvent.ManualProviderName, fields),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The save is already in the library; the others hear about it at their next load.
                logger.LogWarning(ex, "Edit session saved item {EntityId} but could not announce it.", itemId);
            }
        }
    }

    // A video can be held by its file's id or by its own, and the handlers accept either, so a series change on one and a match move on the
    // other are still about one video. Both ids are turned into the video's own before they are compared.
    private async Task<VideoSeriesMovePairs> ReadPairsAsync(IReadOnlyList<EditSessionChange> changes, CancellationToken ct)
    {
        if (items is null)
        {
            return VideoSeriesMovePairs.Read(changes);
        }

        var videoOf = new Dictionary<Guid, Guid>();
        foreach (var id in changes
                     .Where(change => change.Kind is EditSessionChangeKinds.VideoSeries or EditSessionChangeKinds.FileMove)
                     .Select(change => change.EntityId)
                     .Distinct())
        {
            videoOf[id] = await items.ResolveWorkIdForAssetAsync(id, ct).ConfigureAwait(false) ?? id;
        }

        return VideoSeriesMovePairs.Read(changes, id => videoOf.GetValueOrDefault(id, id));
    }

    // The library setting "Save changes into the files" (spec D15) decides in the write list whether a file is really written. This is the
    // one place a session asks: after the data changes are in the library, and never when this save said not to update the files.
    private async Task QueueFilesAsync(EditSessionRequest request, EditSessionResult applied)
    {
        if (fileWrites is null || request.WriteIntoFiles == false || !applied.DataSaved)
        {
            return;
        }

        var saved = applied.Changes.Where(result => result.Status == EditSessionChangeStatuses.Ok).Select(result => result.Id).ToHashSet(StringComparer.Ordinal);
        var entities = request.Changes
            .Where(change => saved.Contains(change.Id) && EditSessionFileWriteRules.ChangesFileContent(change))
            .Select(change => change.EntityId)
            .Distinct()
            .ToList();
        if (entities.Count > 0)
        {
            await fileWrites.QueueAsync(entities, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<List<(EditSessionChange Change, string? Reason)>> CheckAllAsync(
        IReadOnlyList<EditSessionChange> changes,
        IReadOnlyDictionary<Guid, string> refusals,
        VideoSeriesMovePairs pairs,
        CancellationToken ct)
    {
        var results = new List<(EditSessionChange, string?)>(changes.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            results.Add((change, await CheckOneAsync(change, ids, refusals, pairs, ct).ConfigureAwait(false)));
        }

        return results;
    }

    private async Task<string?> CheckOneAsync(
        EditSessionChange change,
        HashSet<string> ids,
        IReadOnlyDictionary<Guid, string> refusals,
        VideoSeriesMovePairs pairs,
        CancellationToken ct)
    {
        if (!ids.Add(change.Id))
        {
            return EditSessionReasons.DuplicateId;
        }

        if (!EditSessionChangeKinds.IsKnown(change.Kind))
        {
            return EditSessionReasons.UnknownKind;
        }

        if (change.EntityId == Guid.Empty)
        {
            return EditSessionReasons.NoTarget;
        }

        if (refusals.TryGetValue(change.EntityId, out var refusal))
        {
            return refusal;
        }

        // A file move that belongs to a series change must still agree with it (same video, same choice), or nothing is saved.
        if (pairs.Refusals.TryGetValue(change.Id, out var pairRefusal))
        {
            return pairRefusal;
        }

        if (!_handlers.TryGetValue(change.Kind, out var handler))
        {
            return EditSessionReasons.NotAvailableYet;
        }

        try
        {
            return handler is IFileFollowingEditSessionChangeHandler following
                ? await following.CheckAsync(change, pairs.FollowingSeriesChanges.Contains(change.Id), ct).ConfigureAwait(false)
                : await handler.CheckAsync(change, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Edit session check failed for a change on item {EntityId}.", change.EntityId);
            return EditSessionReasons.SaveFailed;
        }
    }

    private async Task<EditSessionResult> ApplyAsync(IReadOnlyList<EditSessionChange> changes, IReadOnlySet<string> follows, CancellationToken ct)
    {
        // Changes that can be put back go first and an identity change goes last: it cannot be undone (see the identity handler), so by
        // the time it runs everything before it is already saved, and if it fails those are undone. OrderBy is stable, so the
        // Dashboard's order is kept within each kind.
        var dataChanges = changes
            .Where(change => EditSessionChangeKinds.IsDataChange(change.Kind))
            .OrderBy(change => change.Kind switch
            {
                EditSessionChangeKinds.ChildRematch => 6,
                EditSessionChangeKinds.SiblingMatch => 5,
                EditSessionChangeKinds.Identity or EditSessionChangeKinds.MatchRemoval or EditSessionChangeKinds.ExtraMove => 4,
                // The Wikidata link goes before any provider match change, whatever order they were staged in, so a provider match saved
                // after it finds the person's link already in place and leaves it alone.
                EditSessionChangeKinds.WikidataLink or EditSessionChangeKinds.WikidataRemoval => 3,
                // Supporting files can move files on disk (put back if a later change fails), so they go after the plain data changes.
                EditSessionChangeKinds.SupportingFiles => 2,
                // A video joins its series before the series is put in order, so the order can name the newcomer.
                EditSessionChangeKinds.VideoOrder => 1,
                _ => 0,
            })
            .ToList();
        var moves = changes.Where(change => EditSessionChangeKinds.IsFileChange(change.Kind)).ToList();
        var outcomes = new Dictionary<string, EditSessionChangeResult>(StringComparer.Ordinal);
        var undos = new Stack<(EditSessionChange Change, Func<CancellationToken, Task> Undo)>();

        var dataSaved = true;
        foreach (var change in dataChanges)
        {
            try
            {
                var handler = _handlers[change.Kind];
                var undo = handler is IFileFollowingEditSessionChangeHandler following
                    ? await following.ApplyAsync(change, follows.Contains(change.Id), CancellationToken.None).ConfigureAwait(false)
                    : await handler.ApplyAsync(change, CancellationToken.None).ConfigureAwait(false);
                outcomes[change.Id] = Result(change, EditSessionChangeStatuses.Ok, null);
                if (undo is not null)
                {
                    undos.Push((change, undo));
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Edit session could not save a change on item {EntityId}; undoing the rest of the unit.", change.EntityId);
                outcomes[change.Id] = Result(change, EditSessionChangeStatuses.Failed, ReasonFor(ex));
                dataSaved = false;
                break;
            }
        }

        if (!dataSaved)
        {
            await UndoAsync(undos, outcomes).ConfigureAwait(false);
            foreach (var change in changes.Where(change => !outcomes.ContainsKey(change.Id)))
            {
                outcomes[change.Id] = Result(
                    change,
                    EditSessionChangeStatuses.NotApplied,
                    EditSessionChangeKinds.IsFileChange(change.Kind)
                        ? EditSessionReasons.NotRunBecauseDataNotSaved
                        : EditSessionReasons.UndoneBecauseAnotherFailed);
            }
        }
        else
        {
            foreach (var move in moves)
            {
                try
                {
                    await _handlers[move.Kind].ApplyAsync(move, CancellationToken.None).ConfigureAwait(false);
                    outcomes[move.Id] = Result(move, EditSessionChangeStatuses.Ok, null);
                }
                catch (InvalidOperationException ex)
                {
                    // The physical-files handler's reason names the files that did not move. That sentence goes back to the person in
                    // Review; the Engine log keeps ids only, so the exception (and its message) is not written there.
                    logger.LogWarning("Edit session could not move some files of item {EntityId}; the data changes stay saved.", move.EntityId);
                    outcomes[move.Id] = Result(move, EditSessionChangeStatuses.Failed, ReasonFor(ex));
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Edit session could not move files for item {EntityId}; the data changes stay saved.", move.EntityId);
                    outcomes[move.Id] = Result(move, EditSessionChangeStatuses.Failed, ReasonFor(ex));
                }
            }
        }

        return new EditSessionResult
        {
            Valid = true,
            DataSaved = dataSaved,
            Changes = changes.Select(change => outcomes[change.Id]).ToList(),
        };
    }

    private async Task UndoAsync(
        Stack<(EditSessionChange Change, Func<CancellationToken, Task> Undo)> undos,
        Dictionary<string, EditSessionChangeResult> outcomes)
    {
        while (undos.TryPop(out var entry))
        {
            try
            {
                await entry.Undo(CancellationToken.None).ConfigureAwait(false);
                outcomes[entry.Change.Id] = Result(entry.Change, EditSessionChangeStatuses.NotApplied, EditSessionReasons.UndoneBecauseAnotherFailed);
            }
            catch (Exception ex)
            {
                // The undo itself failed, so this change stays saved. Say so rather than claim it was put back.
                logger.LogError(ex, "Edit session could not undo a change on item {EntityId}.", entry.Change.EntityId);
                outcomes[entry.Change.Id] = Result(entry.Change, EditSessionChangeStatuses.Failed, ReasonFor(ex));
            }
        }
    }

    // Handlers throw plain-English messages for the failures a person can act on (InvalidOperationException); anything else is generic.
    private static string ReasonFor(Exception ex) =>
        ex is InvalidOperationException && !string.IsNullOrWhiteSpace(ex.Message) ? ex.Message : EditSessionReasons.SaveFailed;

    private static EditSessionChangeResult Result(EditSessionChange change, string status, string? reason) => new()
    {
        Id = change.Id,
        Kind = change.Kind,
        EntityId = change.EntityId,
        Status = status,
        Reason = reason,
    };
}
