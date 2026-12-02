namespace MediaEngine.Api.Services.Libraries;

/// <summary>
/// The one lock every change to <c>libraries.json</c> takes (saving the libraries, the single-library edits, the Vault libraries and the
/// folder jobs), so two saves can never read the same file and write over each other.
/// </summary>
internal static class LibraryWriteGate
{
    internal static readonly SemaphoreSlim Gate = new(1, 1);
}
