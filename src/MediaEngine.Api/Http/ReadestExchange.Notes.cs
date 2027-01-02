using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.Reading;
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
        ["red"] = "#ff0000",
        ["green"] = HighlightColor.Green,
        ["blue"] = HighlightColor.Blue,
        ["purple"] = HighlightColor.Purple,
        ["orange"] = "#ff8800",
        ["cyan"] = "#00bcd4",
        ["olive"] = "#808000",
        ["gray"] = "#9e9e9e",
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
        if (item.Original is { Source: "Readest", ExternalId: { } id, Reference: { } json } &&
            id.StartsWith(prefix, StringComparison.Ordinal) && JsonSerializer.Deserialize<Mark>(json) is { } mark &&
            Valid(mark) && id == prefix + Identity(mark))
        {
            return mark with { Text = item.Original.Excerpt, Note = item.Details.Note, Color = color };
        }
        return null;
    }

    private static async Task<IResult> SyncAsync(IServiceProvider services, ReaderDelivery delivery,
        ReadestReceipts receipts, Book book, Stream file, CancellationToken ct)
    {
        if (book.Changes is not { Length: <= 50 } changes || book.Keys is not { Length: <= 10000 } keys ||
            keys.Any(k => k?.K is not { Length: 32 }) || changes.Any(m => !Valid(m)) ||
            changes.Select(Identity).Distinct().Count() != changes.Length)
        {
            return ApiErrors.BadRequest("Check the annotation changes.");
        }
        var known = keys.Select(k => k.K).ToHashSet();
        var profile = delivery.ProfileId;
        var asset = delivery.AssetId;
        var prefix = $"readest:{delivery.DeviceId:N}:{delivery.FullHash}:";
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
                if (current == null || Local(current, file, prefix) is not { } local ||
                    local.Pos0 != change.Pos0 || local.Pos1 != change.Pos1 || local.Text != change.Text)
                {
                    return ApiErrors.Conflict("Review the changed passage in Notebook.");
                }
                var localDigest = Digest(local.Note, local.Color);
                if (digest == receipt.Baseline && localDigest != digest)
                {
                    touched.Remove(key);
                    continue;
                }
                if (localDigest != digest)
                {
                    if (localDigest != receipt.Baseline)
                    {
                        return ApiErrors.Conflict("Both notes changed. Review them before syncing.");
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
            var range = KoReaderEpubPoint.ReadestRange(file, change.Pos0, change.Pos1, change.Text, ct);
            var reference = JsonSerializer.Serialize(change with { Note = null, Text = null });
            var save = new NotebookSave("text", range == null ? null : new(Cfi: range), Excerpt: change.Text,
                Source: "Readest", ExternalId: prefix + key, Reference: reference, ContentHash: delivery.ContentHash,
                Details: new(change.Note, Colors.GetValueOrDefault(change.Color ?? "yellow")));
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

        var add = new List<object>();
        var edit = new List<object>();
        var more = false;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            byItem.TryGetValue(item.Id, out var receipt);
            if (receipt == null && item.Origin != "highlight" || receipt != null && touched.Contains(receipt.Key) ||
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
            target.Add(new
            {
                serverId = receipt.Id,
                receipt.Version,
                key,
                mark.Datetime,
                datetimeUpdated = DateTime.UtcNow.ToString(Stamp, CultureInfo.InvariantCulture),
                drawer = mark.Drawer ?? "lighten",
                color = mark.Color ?? "yellow",
                text = mark.Text ?? "",
                mark.Note,
                mark.PosFormat,
                mark.Pos0,
                mark.Pos1,
            });
        }
        var toApply = new { add, edit, delete = Array.Empty<object>() };
        var result = new { book.Hash, bookId = 1, toApply, more, skippedNoPosition = 0 };
        return Results.Ok(new { results = new[] { result }, unmatched = Array.Empty<string>() });
    }
}
