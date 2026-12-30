using MediaEngine.Processors.Contracts;

namespace MediaEngine.Ingestion.Tests;

internal sealed class EmptyPdfPages : IPdfBookPageReader
{
    public (int PageCount, string[] Pages)? Read(string path, CancellationToken ct) => null;
}
