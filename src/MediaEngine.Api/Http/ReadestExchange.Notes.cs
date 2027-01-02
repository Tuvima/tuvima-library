using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Progress;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Constants;
using MediaEngine.Storage;

namespace MediaEngine.Api.Http;

internal static partial class ReadestExchange
{
    private const string Stamp = "yyyy-MM-dd HH:mm:ss";
    private static readonly Dictionary<string, string> Colors = new()
    {
        ["yellow"] = HighlightColor.Yellow,
        ["red"] = HighlightColor.Red,
        ["green"] = HighlightColor.Green,
        ["blue"] = HighlightColor.Blue,
        ["purple"] = HighlightColor.Purple,
        ["orange"] = HighlightColor.Orange,
        ["cyan"] = HighlightColor.Cyan,
        ["olive"] = HighlightColor.Olive,
        ["gray"] = HighlightColor.Gray,
    };

    // Required wire identifier, never an authorization or integrity check.
    private static string Identity(Mark mark) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(mark.Datetime + "|" + mark.Pos0)));

    private static string Digest(string? note, string? color) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { note = note ?? "", color = color ?? "yellow" })));

    private static string? WireColor(NotebookItem item) =>
        Colors.FirstOrDefault(pair => pair.Value.Equals(item.Details.Color, StringComparison.OrdinalIgnoreCase)).Key;

    private static bool Valid(Mark? mark) => mark is { PosFormat: "xpointer", Pos0.Length: > 0 and <= 1500 } &&
        mark.Pos1 is not { Length: > 1500 } && mark.Text is not { Length: > 4000 } && mark.Note is not { Length: > 4000 } &&
        mark.Drawer is null or "lighten" or "underscore" or "strikeout" or "invert" &&
        (mark.Color == null || Colors.ContainsKey(mark.Color)) &&
        DateTime.TryParseExact(mark.Datetime, Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static Mark? Local(NotebookItem item, Stream file, string prefix)
    {
        var color = WireColor(item);
        if (item.Origin == "highlight" && item.Placement?.Position.Cfi is { } cfi &&
            KoReaderEpubPoint.ReadestPointers(file, cfi) is { } pair &&
            DateTimeOffset.TryParse(item.SavedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var saved))
        {
            return new(saved.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture), "xpointer",
                pair.First, pair.Last, item.Original.Excerpt, item.Details.Note, color, "lighten");
        }
        if (item.Original is { Source: "Readest" or "KOReader", ExternalId: { } id, Reference: { } json } &&
            id.StartsWith(prefix, StringComparison.Ordinal) && JsonSerializer.Deserialize<Mark>(json) is { } mark &&
            Valid(mark) && id == prefix + Identity(mark))
        {
            return mark with { Text = item.Original.Excerpt, Note = item.Details.Note, Color = color };
        }
        return null;
    }

    private static async Task<IResult> SyncAsync(IServiceProvider services, ReaderDelivery delivery,
        AnnotationReceipts receipts, Book book, Stream file, bool deletions, bool koReader, CancellationToken ct)
    {
        if (book.Changes is not { Length: <= 50 } changes || book.Keys is not { Length: <= 10000 } keys ||
            keys.Any(k => k?.K is not { Length: 32 } || !k.K.All(Uri.IsHexDigit)) || changes.Any(m => !Valid(m)) ||
            changes.Select(Identity).Distinct().Count() != changes.Length)
        {
            return ApiErrors.BadRequest("Check the annotation changes.");
        }
        var known = keys.Select(k => k.K.ToLowerInvariant()).ToHashSet();
        if (book.KeysComplete && (known.Count != keys.Length || changes.Any(m => !known.Contains(Identity(m)))))
        {
            return ApiErrors.BadRequest("Incomplete annotation inventory.");
        }
        var removed = (book.RemovedKeys ?? []).ToHashSet(StringComparer.Ordinal);
        if (removed.Count > 0 && (!koReader || !deletions || !book.KeysComplete || removed.Count > 10000 ||
            removed.Any(k => k is not { Length: 32 } || !k.All(Uri.IsHexDigit) || known.Contains(k))))
        {
            return ApiErrors.BadRequest("Invalid annotation removals.");
        }
        var profile = delivery.ProfileId;
        var asset = delivery.AssetId;
        var reader = koReader ? "KOReader" : "Readest";
        var prefix = $"{reader.ToLowerInvariant()}:{delivery.DeviceId:N}:{delivery.FullHash}:";
        NotebookSave Imported(Mark change, string key)
        {
            var range = KoReaderEpubPoint.ReadestRange(file, change.Pos0, change.Pos1, change.Text, ct);
            var reference = JsonSerializer.Serialize(change with { Note = null, Text = null });
            return new NotebookSave("text", range == null ? null : new(Cfi: range), Excerpt: change.Text,
                Source: reader, ExternalId: prefix + key, Reference: reference, ContentHash: delivery.ContentHash,
                Details: new(change.Note, Colors.GetValueOrDefault(change.Color ?? "yellow")));
        }
        async Task ReviewAsync(AnnotationReceipts.Receipt receipt, Mark change)
        {
            var candidate = Imported(change, receipt.Key);
            if (!NotebookService.ValidSave(candidate))
            {
                throw new InvalidDataException();
            }
            await receipts.ReviewAsync(receipt, new(delivery.ContentHash, candidate, Digest(change.Note, change.Color)), ct);
        }
        var notebook = services.GetRequiredService<NotebookService>();
        var repository = services.GetRequiredService<NotebookRepository>();
        var ledger = receipts.List();
        var byKey = ledger.ToDictionary(r => r.Key);
        var byItem = ledger.ToDictionary(r => r.Item);
        NotebookItem[] Items() => repository.List(profile, ct).Where(i => i.AssetId == asset &&
            i.OriginalHash == delivery.ContentHash && i.Details.Correction == null).ToArray();
        var items = Items();
        var itemIndex = items.ToDictionary(i => i.Id);
        var imported = new Dictionary<string, string>();
        var touched = new HashSet<string>();
        foreach (var change in changes)
        {
            ct.ThrowIfCancellationRequested();
            var key = Identity(change);
            touched.Add(key);
            var digest = Digest(change.Note, change.Color);
            if (byKey.TryGetValue(key, out var receipt))
            {
                var current = itemIndex.GetValueOrDefault(receipt.Item);
                if (deletions && receipt.Disposition is "remove" or "removed")
                {
                    if (receipt.Review != null || digest != receipt.Baseline)
                    {
                        await ReviewAsync(receipt, change);
                    }
                    else
                    {
                        touched.Remove(key);
                    }
                    continue;
                }
                if (current == null || Local(current, file, prefix) is not { } local ||
                    local.Pos0 != change.Pos0 || local.Pos1 != change.Pos1 || local.Text != change.Text)
                {
                    return ApiErrors.Conflict("Review the changed passage in Notebook.");
                }
                var localDigest = Digest(local.Note, local.Color);
                if (receipt.Review != null)
                {
                    await ReviewAsync(receipt, change);
                    continue;
                }
                if (digest == receipt.Baseline && localDigest != digest)
                {
                    touched.Remove(key);
                    continue;
                }
                if (localDigest != digest)
                {
                    if (localDigest != receipt.Baseline)
                    {
                        await ReviewAsync(receipt, change);
                        continue;
                    }
                    var details = current.Details with
                    {
                        Note = change.Note,
                        Color = change.Color == local.Color ? current.Details.Color : Colors.GetValueOrDefault(change.Color ?? "yellow"),
                    };
                    if (await notebook.EditAsync(profile, asset, current.Id, new(current.Origin, current.Revision, details), ct)
                        != NotebookWriteStatus.Saved)
                    {
                        return ApiErrors.Conflict("Review the updated note in Notebook.");
                    }
                }
                await receipts.RecordAsync(current.Id, key, digest, false, receipt.Version, ct);
                continue;
            }
            var save = Imported(change, key);
            if ((await notebook.AddAsync(profile, asset, new(delivery.ContentHash, [save]), ct)).Status != NotebookWriteStatus.Saved)
            {
                return ApiErrors.Conflict("Review the imported note in Notebook.");
            }
            imported[key] = digest;
        }
        if (imported.Count > 0)
        {
            foreach (var row in Items().Where(i => i.Original.ExternalId?.StartsWith(prefix, StringComparison.Ordinal) == true))
            {
                var key = row.Original.ExternalId![prefix.Length..];
                if (imported.TryGetValue(key, out var digest))
                {
                    await receipts.RecordAsync(row.Id, key, digest, false, 0, ct);
                }
            }
        }

        var delete = new List<ReadestDeletion>();
        if (deletions && book.KeysComplete)
        {
            foreach (var receipt in ledger)
            {
                ct.ThrowIfCancellationRequested();
                // KOReader may expose only a subset of annotations. Require evidence
                // of a previously synced local entry before treating absence as deletion.
                if (koReader && !known.Contains(receipt.Key) && !removed.Contains(receipt.Key) ||
                    touched.Contains(receipt.Key) || receipt.Disposition is "restore" or "removed")
                {
                    continue;
                }
                if (receipt.Disposition == "remove")
                {
                    if (!known.Contains(receipt.Key))
                    {
                        await receipts.AcknowledgeRemovalAsync(receipt.Id, ct);
                    }
                    else if (receipt.Review == null && delete.Count < 50)
                    {
                        delete.Add(new(receipt.Id, receipt.Key, null));
                    }
                    continue;
                }
                // Only a complete inventory can omit a previously confirmed mark.
                // Never interpret a filtered local view or an unacknowledged add as a delete.
                if (known.Contains(receipt.Key) || receipt.Baseline == null ||
                    !itemIndex.TryGetValue(receipt.Item, out var current))
                {
                    continue;
                }
                touched.Add(receipt.Key);
                var queued = await receipts.ReviewAsync(receipt, new(delivery.ContentHash, null, null), ct);
                if (queued && receipt.Review == null && receipt.Offered == null &&
                    current.Details.Tags is not { Length: > 0 } && current.Details.Collections is not { Length: > 0 } &&
                    Digest(current.Details.Note, WireColor(current)) == receipt.Baseline)
                {
                    await notebook.DecideAsync(profile, asset, current.Id,
                        new(reader.ToLowerInvariant(), current.Revision, receipt.Id, receipt.Version + 1), ct);
                }
            }
        }
        var add = new List<ReadestAnnotation>();
        var edit = new List<ReadestAnnotation>();
        var more = false;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            byItem.TryGetValue(item.Id, out var receipt);
            if (receipt?.Review != null || receipt?.Disposition is "remove" or "removed" ||
                receipt == null && item.Origin != "highlight" || receipt != null && touched.Contains(receipt.Key) ||
                receipt != null && !known.Contains(receipt.Key) && receipt.Baseline != null)
            {
                continue;
            }
            // Skip unchanged entries before opening and parsing the EPUB for range conversion.
            var digest = Digest(item.Details.Note, WireColor(item));
            if (receipt?.Baseline == digest || Local(item, file, prefix) is not { } mark)
            {
                continue;
            }
            var key = Identity(mark);
            if (receipt != null && receipt.Key != key ||
                receipt == null && (known.Contains(key) || touched.Contains(key) || byKey.ContainsKey(key)))
            {
                continue;
            }
            if (add.Count + edit.Count >= 50)
            {
                more = true;
                break;
            }
            if (receipt?.Offered != digest)
            {
                receipt = await receipts.RecordAsync(item.Id, key, digest, true, receipt?.Version ?? 0, ct);
            }
            if (receipt == null)
            {
                continue;
            }
            touched.Add(key);
            var target = known.Contains(key) ? edit : add;
            target.Add(new ReadestAnnotation(receipt.Id, receipt.Version, key, mark.Datetime,
                DateTime.UtcNow.ToString(Stamp, CultureInfo.InvariantCulture), mark.Drawer ?? "lighten",
                mark.Color ?? "yellow", mark.Text ?? "", mark.Note, mark.PosFormat, mark.Pos0, mark.Pos1));
        }
        var result = new ReadestBookResult(book.Hash, 1, new ReadestChanges(add, edit, delete), more, 0);
        return Results.Ok(new ReadestExchangeResponse([result], []));
    }
}
