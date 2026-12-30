namespace MediaEngine.Processors.Contracts;

/// <summary>The host provides bounded PDF text extraction without OCR or persistence.</summary>
public interface IPdfBookPageReader
{
    (int PageCount, string[] Pages)? Read(string path, CancellationToken ct);
}
