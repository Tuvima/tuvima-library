using System.Text;
using System.Text.Json;
using MediaEngine.Contracts.Reading;

namespace MediaEngine.Api.Endpoints;

internal static class NotebookFile
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static NotebookDownload Create(NotebookView view, NotebookExport request)
    {
        var ids = request.Ids?.ToHashSet();
        var editions = view.Editions.ToDictionary(row => row.AssetId);
        var items = view.Items.Where(item => ids is null || ids.Contains(item.Id)).Select(item =>
        {
            // Only explicit exports of the profile's own native selection in the still
            // accessible original file may carry an excerpt. Never include imported text
            // or recover content from the underlying film, transcript or book.
            var include = request.IncludeExcerpts && item.Origin == "highlight" &&
                editions.TryGetValue(item.AssetId, out var source) && source.ContentHash == item.OriginalHash;
            return item with { Original = item.Original with { Excerpt = include ? item.Original.Excerpt : null } };
        }).ToArray();

        if (request.Format == "json")
        {
            return new("notebook.json", "application/json", JsonSerializer.Serialize(items, Json));
        }

        var text = new StringBuilder();
        if (request.Format == "csv")
        {
            text.AppendLine("Title,Source,Kind,Label,Note,Excerpt,Tags,Collections,Color,Asset,Version,Reference,Original position,Placement,Saved");
        }

        foreach (var item in items)
        {
            var save = item.Original;
            var details = item.Details;
            string?[] cells =
            [
                item.Title, save.Source, save.Kind, save.Label, details.Note, save.Excerpt,
                string.Join(", ", details.Tags ?? []), string.Join(", ", details.Collections ?? []),
                details.Color, item.AssetId.ToString("D"), item.OriginalHash, save.Reference,
                JsonSerializer.Serialize(save.Position), JsonSerializer.Serialize(item.Placement), item.SavedAt,
            ];
            if (request.Format == "csv")
            {
                text.AppendLine(string.Join(',', cells.Select(Cell)));
            }
            else
            {
                text.Append("## ").AppendLine(Markdown(item.Title)).AppendLine();
                foreach (var cell in cells.Skip(1).OfType<string>().Where(value => value.Length > 0 && value != "null"))
                {
                    text.Append("- ").AppendLine(Markdown(cell));
                }
                text.AppendLine();
            }
        }
        return request.Format == "csv" ? new("notebook.csv", "text/csv", text.ToString())
            : new("notebook.md", "text/markdown", text.ToString());
    }

    private static string Cell(string? value)
    {
        var content = value ?? "";
        var trimmed = content.TrimStart();
        if (trimmed.Length > 0 && "=+-@".Contains(trimmed[0]))
        {
            content = "'" + content;
        }
        return "\"" + content.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string Markdown(string value)
    {
        var line = new StringBuilder();
        foreach (var ch in value)
        {
            if ("\\#[]()<>!*_~|`".Contains(ch))
            {
                line.Append('\\');
            }
            line.Append(char.IsControl(ch) ? ' ' : ch);
        }
        return line.ToString();
    }
}
