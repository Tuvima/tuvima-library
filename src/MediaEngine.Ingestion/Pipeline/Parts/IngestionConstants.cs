using MediaEngine.Domain;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Values the ingestion parts share.</summary>
internal static class IngestionConstants
{
    // Stable GUID representing the local-file processor as a "provider".
    // Used as ProviderId in MetadataClaim rows so the scoring engine can weight it.
    internal static readonly Guid LocalProcessorProviderId = WellKnownProviders.LocalProcessor;

    internal const string AwaitingSource = "indexed locally pending source access";
    internal const string CoverSourceEmbedded = "embedded";
    internal const string CoverSourceFolder = "folder";

    // Extensions that are never media files and must be skipped by the batch
    // scanner and polling sweep.  These can appear in watch folders as sidecar
    // data (e.g. MANIFEST.json written by the test generator) or alongside
    // media files (e.g. cover art, subtitle tracks).
    internal static readonly HashSet<string> NonMediaExtensions =
        new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".xml", ".opf", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp",
        ".txt", ".md", ".nfo", ".lrc", ".srt", ".vtt", ".ass", ".sub", ".idx",
        ".log", ".db", ".db-wal", ".db-shm", ".lnk", ".ini", ".cfg",
    };
}
