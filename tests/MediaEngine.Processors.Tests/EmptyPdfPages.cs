using MediaEngine.Processors.Contracts;

namespace MediaEngine.Processors.Tests;

internal sealed class EmptyPdfPages : IPdfBookPageReader
{
    public (int PageCount, string[] Pages)? Read(string path, CancellationToken ct) => null;
}
