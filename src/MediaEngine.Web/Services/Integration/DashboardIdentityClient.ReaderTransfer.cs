using System.Xml;
using System.Xml.Linq;

namespace MediaEngine.Web.Services.Integration;

public sealed record ReaderTransferItem(Guid Asset, string Title, string Format)
{
    public string Address => $"/engine-reader-copy/{Asset:D}/file.{Format}";
    public Dictionary<string, object> Attributes => new()
    {
        ["download"] = $"Library-{string.Concat(Title.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-').Take(80))}-{Asset:N}.{Format}",
    };
}

public sealed record ReaderTransferPage(ReaderTransferItem[] Items, Guid? After);

public sealed partial class DashboardIdentityClient
{
    // Consume only Library's authorized OPDS feed. No reader password, external recipient,
    // provider redirect or arbitrary URL from a feed is used for a local file transfer.
    public async Task<ReaderTransferPage?> ReaderTransfersAsync(string query, Guid? after, CancellationToken ct = default)
    {
        var path = "/read/opds?q=" + Uri.EscapeDataString(query) + (after.HasValue ? $"&after={after:D}" : "");
        try
        {
            using var response = await Client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "application/atom+xml")
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var xml = XmlReader.Create(stream, new XmlReaderSettings
            {
                Async = true,
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 1024 * 1024,
            });
            var feed = await XElement.LoadAsync(xml, LoadOptions.None, ct);
            XNamespace atom = "http://www.w3.org/2005/Atom";
            if (feed.Name != atom + "feed")
            {
                return null;
            }

            var items = new List<ReaderTransferItem>();
            Guid? last = null;
            foreach (var entry in feed.Elements(atom + "entry"))
            {
                var id = entry.Element(atom + "id")?.Value;
                if (id is null || !id.StartsWith("urn:uuid:", StringComparison.Ordinal) ||
                    !Guid.TryParseExact(id[9..], "D", out var asset) || asset == Guid.Empty)
                {
                    return null;
                }

                last = asset;
                var type = entry.Elements(atom + "link")
                    .FirstOrDefault(link => (string?)link.Attribute("rel") == "http://opds-spec.org/acquisition")
                    ?.Attribute("type")?.Value;
                var format = type switch { "application/epub+zip" => "epub", "application/pdf" => "pdf", _ => null };
                if (format is not null && entry.Element(atom + "title")?.Value is { Length: > 0 } title)
                {
                    items.Add(new(asset, title, format));
                }
            }
            return new ReaderTransferPage(items.ToArray(),
                feed.Elements(atom + "link").Any(link => (string?)link.Attribute("rel") == "next") ? last : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or XmlException or OperationCanceledException)
        {
            return null;
        }
    }
}
