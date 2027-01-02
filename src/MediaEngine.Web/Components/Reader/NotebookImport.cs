using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Contracts.Reading;

namespace MediaEngine.Web.Components.Reader;

/// <summary>Keep foreign positions as evidence. A file selected by a reader doesn't prove edition identity.</summary>
public static class NotebookImport
{
    // A device percentage is suitable for a reviewed manual copy only. It cannot locate a passage.
    public static (string Title, int Percent, bool Finished) KoboProgress(string json)
    {
        using var document = JsonDocument.Parse(json, new() { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Field(root, "format") != "tuvima-kobo-1" ||
            Field(root, "sha") is not { Length: 64 } sha || !sha.All(Uri.IsHexDigit) ||
            Field(root, "title") is not { Length: > 0 and <= 500 } title || string.IsNullOrWhiteSpace(title) ||
            !root.TryGetProperty("progress", out var progress) || progress.ValueKind != JsonValueKind.Object ||
            !progress.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number ||
            !status.TryGetInt32(out var state) || state is < 0 or > 2 ||
            !progress.TryGetProperty("percent", out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDecimal(out var percent) || percent is < 0 or > 100)
        {
            throw new JsonException();
        }
        return (title, (int)percent, state == 2);
    }

    public static NotebookSave[] Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new() { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException();
        }
        if (root.TryGetProperty("documents", out var books))
        {
            if (books.ValueKind != JsonValueKind.Array || books.GetArrayLength() != 1 ||
                books[0].ValueKind != JsonValueKind.Object)
            {
                throw new JsonException();
            }
            root = books[0];
        }

        var kobo = Field(root, "format") == "tuvima-kobo-1";
        var originalHash = kobo ? Field(root, "sha")?.ToLowerInvariant() : null;
        if (kobo && (originalHash is not { Length: 64 } || !originalHash.All(Uri.IsHexDigit) ||
            root.TryGetProperty("booknotes", out _)))
        {
            throw new JsonException();
        }
        var koboIds = new HashSet<string>(StringComparer.Ordinal);
        var native = Field(root, "$format") == "readest-annotations";
        var title = Field(root, "title");
        if (native)
        {
            if (kobo || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != 1 ||
                !root.TryGetProperty("book", out var book) || book.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("annotations", out _) || root.TryGetProperty("booknotes", out _))
            {
                throw new JsonException();
            }
            title = Field(book, "title");
        }
        var readest = root.TryGetProperty(native ? "annotations" : "booknotes", out var entries);
        if ((!readest && !root.TryGetProperty("entries", out entries)) ||
            entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 500)
        {
            throw new JsonException();
        }

        var saves = new List<NotebookSave>();
        var counts = new Dictionary<string, int>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException();
            }
            if (Field(entry, "deletedAt") is not null || Field(entry, "type") is "ink" or "form")
            {
                continue;
            }

            if (native && Field(entry, "type") is not ("annotation" or "bookmark" or "excerpt"))
            {
                continue;
            }
            var text = Field(entry, "text");
            var note = Field(entry, "note");
            var reference = string.Join(" · ", new[] { "chapter", "page", "cfi", "pos0", "pos1", "xpointer0", "xpointer1", "time", "startOffset", "endOffset" }
                .Select(key => Field(entry, key) is { } value ? $"{key} {value}" : null).OfType<string>());
            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(note) && reference.Length == 0)
            {
                continue;
            }

            // Even identical rows without IDs can be independent highlights in one export.
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.GetRawText())));
            counts[key] = counts.GetValueOrDefault(key) + 1;
            var id = Field(entry, "id") ?? $"{key}.{counts[key]}";
            if (kobo && (id.Length != 129 || id[64] != '.' || !id[..64].All(Uri.IsHexDigit) ||
                !id[65..].All(Uri.IsHexDigit) || !koboIds.Add(id[..64])))
            {
                throw new JsonException();
            }
            // The selected Library file may have been replaced since the device received it.
            // Preserve the source fingerprint without treating foreign locators as verified positions.
            saves.Add(new("text", Label: title, Excerpt: text, Source: kobo ? "Kobo" : readest ? "Readest" : "KOReader",
                ExternalId: id, Reference: reference, ContentHash: originalHash, Details: new(Note: note)));
        }

        return saves.Count == 0 ? throw new JsonException() : saves.ToArray();
    }

    private static string? Field(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        } : null;
}
