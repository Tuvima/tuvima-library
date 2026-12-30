using MediaEngine.Processors.Contracts;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace MediaEngine.Application.LocalAssets;

/// <summary>Reuse the PDF text reader for likely publication pages, preserving labelled line breaks.</summary>
internal sealed class PdfBookPageReader : IPdfBookPageReader
{
    public (int PageCount, string[] Pages)? Read(string path, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            ct.ThrowIfCancellationRequested();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = DocumentTextReader.OpenPdf(stream);
            var total = document.NumberOfPages;
            if (total < 1)
            {
                return null;
            }

            var pages = new List<string>();
            foreach (var index in Enumerable.Range(1, Math.Min(total, 3))
                         .Union(Enumerable.Range(Math.Max(1, total - 1), Math.Min(total, 2))))
            {
                budget.Token.ThrowIfCancellationRequested();
                var page = document.GetPage(index);
                if (page.Letters.Count is > 0 and <= 16_384)
                {
                    var text = ContentOrderTextExtractor.GetText(page, false);
                    if (text.Length <= 16_384)
                    {
                        pages.Add(text);
                    }
                }
            }

            budget.Token.ThrowIfCancellationRequested();
            return (total, pages.ToArray());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Optional local hints. Reject partial evidence on a parse failure or timeout.
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
