using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Values the ingestion parts share.</summary>
internal static class IngestionConstants
{
    // Stable GUID representing the local-file processor as a "provider".
    // Used as ProviderId in MetadataClaim rows so the scoring engine can weight it.
    internal static readonly Guid LocalProcessorProviderId = WellKnownProviders.LocalProcessor;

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
        ".txt", ".md", ".nfo", ".srt", ".vtt", ".ass", ".sub", ".idx",
        ".log", ".db", ".db-wal", ".db-shm", ".lnk", ".ini", ".cfg",
    };
}
