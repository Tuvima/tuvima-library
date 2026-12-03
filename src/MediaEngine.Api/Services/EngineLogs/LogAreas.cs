namespace MediaEngine.Api.Services.EngineLogs;

/// <summary>
/// Groups the Engine's logger names (Serilog's <c>SourceContext</c>) into the plain areas the Logs page offers.
/// The project a logger lives in decides first; wording in the name decides the rest.
/// </summary>
public static class LogAreas
{
    public const string Ingestion = "Ingestion";
    public const string Playback = "Playback";
    public const string Network = "Network";
    public const string Providers = "Providers";
    public const string Security = "Security";
    public const string Ai = "AI";
    public const string Other = "Other";

    /// <summary>Every area, in the order the page lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Ingestion, Playback, Network, Providers, Security, Ai, Other];

    // Checked in order; the first match wins. Security and AI come first so a "SignIn" or "Whisper" logger is never
    // swallowed by a broader word further down.
    private static readonly (string Area, string[] Prefixes, string[] Words)[] Rules =
    [
        (Security,
            ["MediaEngine.Identity"],
            ["Security", "Authenticat", "Authoriz", "Passkey", "SignIn", "Credential", "Account", "Pairing", "Invitation"]),
        (Ai,
            ["MediaEngine.AI"],
            ["Whisper", "DescriptionIntelligence", "ModelAutoDownload", "ModelLifecycle", "VibeBatch", "SeriesAlign", "HardwareBenchmark", "LocalAi"]),
        (Playback,
            [],
            ["Playback", "Hls", "Encode", "Transcod", "Stream", "Telemetry", "WatchTogether"]),
        (Network,
            ["Microsoft.AspNetCore", "System.Net"],
            ["Network", "Connectivity", "PortMapping", "Upnp", "Discovery"]),
        (Providers,
            ["MediaEngine.Providers"],
            ["Provider", "Wikidata", "MusicBrainz", "Tmdb", "Tvdb", "Retail", "Enrichment", "Hydration", "Harvest"]),
        (Ingestion,
            ["MediaEngine.Ingestion"],
            ["Ingestion", "Pipeline", "Watcher", "Scan", "Organi", "Reconciliation", "Retag", "Sweep", "Intake", "Library"]),
    ];

    // Application areas that did not exist as folders of the shell's services (health pass WP28 part A). A logger that moved
    // into one of them must group as it did under MediaEngine.Api.Services, so the folder name is not read as a word of its
    // name. Areas that were shell folders (Playback and the rest) keep their segment: it was part of the old name too. A new
    // area name that never was a shell folder must be added here.
    private static readonly string[] NewApplicationAreas =
        ["Pipeline", "Enrichment", "LibraryActivity", "ProviderStatus", "Upkeep", "Setup", "Diagnostics"];

    private const string ApplicationPrefix = "MediaEngine.Application.";

    /// <summary>The area for a logger name; <see cref="Other"/> when nothing fits or the name is missing.</summary>
    public static string Classify(string? sourceContext)
    {
        if (string.IsNullOrWhiteSpace(sourceContext))
        {
            return Other;
        }

        sourceContext = WithoutNewAreaSegment(sourceContext);

        foreach (var (area, prefixes, _) in Rules)
        {
            if (prefixes.Any(prefix => sourceContext.StartsWith(prefix, StringComparison.Ordinal)))
            {
                return area;
            }
        }

        foreach (var (area, _, words) in Rules)
        {
            if (words.Any(word => sourceContext.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                return area;
            }
        }

        return Other;
    }

    private static string WithoutNewAreaSegment(string sourceContext)
    {
        if (!sourceContext.StartsWith(ApplicationPrefix, StringComparison.Ordinal))
        {
            return sourceContext;
        }

        var rest = sourceContext.AsSpan(ApplicationPrefix.Length);
        var dot = rest.IndexOf('.');
        if (dot <= 0)
        {
            return sourceContext;
        }

        var segment = rest[..dot];
        foreach (var area in NewApplicationAreas)
        {
            if (segment.SequenceEqual(area))
            {
                return string.Concat(ApplicationPrefix, rest[(dot + 1)..]);
            }
        }

        return sourceContext;
    }

    /// <summary>Matches a requested area name to a known one, ignoring case; <see langword="null"/> when unknown.</summary>
    public static string? Normalize(string? area) =>
        All.FirstOrDefault(known => string.Equals(known, area?.Trim(), StringComparison.OrdinalIgnoreCase));
}
