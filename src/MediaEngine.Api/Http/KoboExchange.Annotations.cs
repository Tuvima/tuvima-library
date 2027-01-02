using System.Security.Cryptography;
using System.Text.Json;
using MediaEngine.Api.Security;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Reading;
using MediaEngine.Storage;

namespace MediaEngine.Api.Http;

internal static partial class KoboExchange
{
    private sealed record Note(Mark Mark, string Saved, string Revision);
    private sealed record Snapshot(NotebookItem[] Items, Note[] Notes, AnnotationReceipts.Receipt[] Rows,
        string Version, bool Held);

    private static bool AllowsDeletion(HttpContext http) =>
        http.User.HasClaim(TuvimaClaimTypes.ClientVersion, "kobo-2") || http.User.HasClaim(TuvimaClaimTypes.ClientVersion, "kobo-4");

    private static bool AllowsHighlights(HttpContext http) =>
        http.User.HasClaim(TuvimaClaimTypes.ClientVersion, "kobo-3") || http.User.HasClaim(TuvimaClaimTypes.ClientVersion, "kobo-4");

    private static string Fingerprint(object value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string Details(NotebookItem item) => Details(item.Details);
    private static string Details(NotebookDetails details) =>
        Fingerprint(new { note = details.Note ?? "", color = (details.Color ?? "#F6F3B3").ToUpperInvariant() });

    private static Mark ToMark(NotebookItem item) =>
        JsonSerializer.Deserialize<Mark>(item.Original.Reference!)! with
        { Note = item.Details.Note, Color = item.Details.Color, Text = item.Original.Excerpt };

    // Project a native selection for this delivery only. Keep the original Notebook
    // identity for edits and never persist a second copy of the passage.
    private static NotebookItem? Project(NotebookItem item, ReaderDelivery delivery, string prefix, List<KoboAnchor> anchors)
    {
        if (item.Origin != "highlight" || item.AssetId != delivery.AssetId || item.OriginalHash != delivery.ContentHash ||
            item.Details.Correction != null || item.Placement?.Position.Cfi is not { Length: <= 4096 } cfi ||
            string.IsNullOrWhiteSpace(item.Original.Excerpt) || item.Original.Excerpt.Length > 4000 ||
            !cfi.StartsWith("epubcfi(", StringComparison.Ordinal) || !cfi.EndsWith(')') ||
            cfi[8..^1].Split(',') is not [var common, var left, var right])
        {
            return null;
        }

        KoboAnchor? Endpoint(string part, out int offset)
        {
            offset = 0;
            var colon = part.LastIndexOf(':');
            return colon > 0 && part.StartsWith('/') && int.TryParse(part.AsSpan(colon + 1),
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out offset)
                ? Locate(anchors, $"epubcfi({common}{part})") : null;
        }

        var start = Endpoint(left, out var from);
        var end = Endpoint(right, out var until);
        if (start == null || end == null || start.File != end.File)
        {
            return null;
        }

        var key = Guid.ParseExact(Fingerprint(new { prefix, delivery.ProfileId, delivery.AssetId, item.Id })[..32], "N").ToString("D");
        var mark = new Mark(key, item.Original.Excerpt, null, null, start.File, start.Id, from, end.Id, until);
        var range = Range(anchors, mark);
        if (range == null)
        {
            return null;
        }

        var save = new NotebookSave("text", new(Cfi: range), Excerpt: mark.Text, Source: "Kobo", ExternalId: prefix + key,
            Reference: JsonSerializer.Serialize(mark with { Text = null }), ContentHash: delivery.ContentHash,
            Details: new(Note: item.Details.Note, Color: item.Details.Color));
        return NotebookService.ValidSave(save) ? item with { Original = save } : null;
    }

    private static async Task<Snapshot> SnapshotAsync(NotebookService notebook, NotebookSource source,
        ReaderDelivery delivery, string prefix, AnnotationReceipts ledger, bool deletions, List<KoboAnchor>? anchors, CancellationToken ct)
    {
        var view = await notebook.ReadAsync(delivery.ProfileId, [source], ct);
        var rows = ledger.List();
        var native = new List<NotebookItem>();
        if (anchors != null)
        {
            var known = rows.ToDictionary(r => r.Key);
            foreach (var entry in view.Items)
            {
                ct.ThrowIfCancellationRequested();
                if (Project(entry, delivery, prefix, anchors) is not { } projected)
                {
                    continue;
                }
                var key = projected.Original.ExternalId![prefix.Length..];
                var receipt = known.GetValueOrDefault(key) ??
                    await ledger.RecordAsync(entry.Id, key, Details(entry), true, 0, ct);
                if (receipt?.Item == entry.Id)
                {
                    native.Add(projected);
                }
            }
            if (native.Count > 0)
            {
                rows = ledger.List();
            }
        }
        var items = view.Items.Where(i => i.OriginalHash == delivery.ContentHash && i.Original.Source == "Kobo" &&
            i.Original.ExternalId?.StartsWith(prefix, StringComparison.Ordinal) == true && i.Original.Reference != null)
            .Concat(native).DistinctBy(i => i.Original.ExternalId).OrderBy(i => i.Original.ExternalId, StringComparer.Ordinal).ToArray();
        var notes = items.Select(i => new Note(ToMark(i), i.SavedAt, i.Revision)).ToArray();
        var ids = items.Select(i => i.Id).ToHashSet();
        // Kobo replaces a book's full annotation set. Withhold it during review, including
        // when a local-only removal or an edition correction could look like a deletion.
        var held = items.Any(i => i.Details.Correction != null) || rows.Any(r => r.Review != null ||
            (r.Disposition is "remove" or "removed" ? !deletions || ids.Contains(r.Item) : !ids.Contains(r.Item)));
        var version = Fingerprint(new
        {
            delivery.FullHash,
            notes,
            // A review can restore the same text after a device-side deletion. Its old
            // validator must not acknowledge that restoration before it is served.
            receipts = rows.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => new { r.Key, r.Version }),
        });
        return new(items, notes, rows, version, held);
    }

    private static async Task ConfirmAsync(Snapshot snapshot, AnnotationReceipts ledger, CancellationToken ct)
    {
        var items = snapshot.Items.ToDictionary(i => i.Id);
        foreach (var row in snapshot.Rows)
        {
            if (row.Disposition == "remove")
            {
                await ledger.AcknowledgeRemovalAsync(row.Id, ct);
            }
            else if (items.TryGetValue(row.Item, out var item))
            {
                var digest = Details(item);
                if (row.Baseline != digest || row.Disposition == "restore")
                {
                    await ledger.RecordAsync(item.Id, row.Key, digest, false, row.Version, ct);
                }
            }
        }
    }

    private static async Task<IResult> ApplyAsync(Update change, Snapshot snapshot, NotebookService notebook,
        NotebookSource source, ReaderDelivery delivery, string prefix, AnnotationReceipts ledger,
        List<KoboAnchor> anchors, bool deletions, CancellationToken ct)
    {
        var marks = change.Marks ?? [];
        var deleted = change.Deleted ?? [];
        var ids = marks.Select(m => m?.Id).Concat(deleted).ToArray();
        if (ids.Length is < 1 or > 100 || deleted.Length > 0 && !deletions ||
            ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 100 || id.Any(char.IsControl)) ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
        {
            return ApiErrors.BadRequest("Invalid annotation changes.");
        }
        var profile = delivery.ProfileId;
        var asset = delivery.AssetId;
        var hash = delivery.ContentHash;
        var rows = snapshot.Rows.ToDictionary(r => r.Key);
        var items = snapshot.Items.ToDictionary(i => i.Original.ExternalId![prefix.Length..]);
        var updates = new List<NotebookSave>();
        foreach (var mark in marks)
        {
            var cfi = Range(anchors, mark);
            var reference = JsonSerializer.Serialize(mark with { Text = null, Note = null });
            var save = new NotebookSave("text", cfi == null ? null : new NotebookPosition(Cfi: cfi),
                Excerpt: mark.Text, Source: "Kobo", ExternalId: prefix + mark.Id, Reference: reference,
                ContentHash: hash, Details: new(Note: mark.Note, Color: mark.Color));
            if (!NotebookService.ValidSave(save) || items.TryGetValue(mark.Id, out var original) &&
                (ToMark(original) with { Note = null, Color = null }) != (mark with { Note = null, Color = null }))
            {
                return ApiErrors.Conflict("Review the changed Kobo passage.");
            }
            updates.Add(save);
        }
        if (deleted.Any(id => !rows.ContainsKey(id)))
        {
            return ApiErrors.Unprocessable("Unknown annotation for this delivery.");
        }

        var added = new Dictionary<string, string>();
        foreach (var save in updates)
        {
            var key = save.ExternalId![prefix.Length..];
            var incoming = Details(save.Details!);
            var receipt = rows.GetValueOrDefault(key);
            var current = items.GetValueOrDefault(key);
            if (receipt == null && current == null)
            {
                if ((await notebook.AddAsync(profile, asset, new(hash, [save]), ct)).Status != NotebookWriteStatus.Saved)
                {
                    return ApiErrors.Conflict("Review annotations in Library.");
                }
                added[key] = incoming;
                continue;
            }
            if (receipt == null && current != null)
            {
                // Existing pairings have no common baseline until both copies agree.
                receipt = await ledger.RecordAsync(current.Id, key, incoming, false, 0, ct);
                if (receipt != null && Details(current) != incoming)
                {
                    await ledger.ReviewAsync(receipt, new(hash, save, incoming), ct);
                    continue;
                }
            }
            if (receipt == null || current != null && (receipt.Item != current.Id || current.Details.Correction != null))
            {
                return ApiErrors.Conflict("Refresh this annotation.");
            }
            if (receipt.Review != null)
            {
                await ledger.ReviewAsync(receipt, new(hash, save, incoming), ct);
                continue;
            }
            if (incoming == receipt.Baseline)
            {
                continue;
            }
            if (current == null)
            {
                if (deletions && receipt.Disposition is "remove" or "removed")
                {
                    await ledger.ReviewAsync(receipt, new(hash, save, incoming), ct);
                }
                continue;
            }
            var local = Details(current);
            if (local != incoming && local != receipt.Baseline)
            {
                await ledger.ReviewAsync(receipt, new(hash, save, incoming), ct);
                continue;
            }
            if (local != incoming && await notebook.EditAsync(profile, asset, current.Id, new(current.Origin, current.Revision,
                current.Details with { Note = save.Details!.Note, Color = save.Details.Color }), ct) != NotebookWriteStatus.Saved)
            {
                return ApiErrors.Conflict("Refresh this annotation.");
            }
            await ledger.RecordAsync(current.Id, key, incoming, false, receipt.Version, ct);
        }
        if (added.Count > 0)
        {
            var updated = await notebook.ReadAsync(profile, [source], ct);
            foreach (var item in updated.Items.Where(i => i.Original.Source == "Kobo" && i.OriginalHash == hash &&
                i.Original.ExternalId?.StartsWith(prefix, StringComparison.Ordinal) == true))
            {
                var key = item.Original.ExternalId![prefix.Length..];
                if (added.TryGetValue(key, out var digest))
                {
                    await ledger.RecordAsync(item.Id, key, digest, false, 0, ct);
                }
            }
        }
        foreach (var key in deleted)
        {
            var receipt = rows[key];
            if (receipt.Disposition == "removed" || receipt.Disposition == "restore")
            {
                continue;
            }
            if (receipt.Disposition == "remove")
            {
                await ledger.AcknowledgeRemovalAsync(receipt.Id, ct);
                continue;
            }
            if (!items.TryGetValue(key, out var current) || current.Id != receipt.Item || current.Details.Correction != null)
            {
                return ApiErrors.Conflict("Refresh this annotation.");
            }
            var queued = await ledger.ReviewAsync(receipt, new(hash, null, null), ct);
            if (queued && receipt.Review == null && Details(current) == receipt.Baseline &&
                current.Details.Tags is not { Length: > 0 } && current.Details.Collections is not { Length: > 0 })
            {
                await notebook.DecideAsync(profile, asset, current.Id,
                    new("kobo", current.Revision, receipt.Id, receipt.Version + 1), ct);
            }
        }
        return Results.Ok(new { saved = true });
    }
}
