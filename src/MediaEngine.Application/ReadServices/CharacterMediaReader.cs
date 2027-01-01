using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using MediaEngine.AI.Configuration;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Contracts.Universe;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using VersOne.Epub;
using static MediaEngine.Storage.CharacterMediaRepository;

namespace MediaEngine.Application.ReadServices;

/// <summary>Read evidence from the profile's editions. Cache coordinates only, never text or a profile's verdict.</summary>
public sealed partial class CharacterMediaReader(
    CharacterMediaRepository repository, ISubtitleIndexRepository subtitles, IMemoryCache cache,
    ILogger<CharacterMediaReader> logger, AiSettings settings, ModelInventory inventory)
{
    internal sealed record Evidence(Guid Person, string Work, bool Appears);
    private static readonly SemaphoreSlim Scan = new(1);

    internal sealed record ScanResult(List<Evidence> Hits, NarrationCoverageDto? Narration);

    internal async Task<ScanResult> ReadAsync(string universe, IReadOnlyList<FictionalEntity> all,
        IReadOnlySet<string> visible, CharacterSpoilerView view, Guid profile, CancellationToken ct)
    {
        var people = all.Where(e => e.EntitySubType == FictionalEntityType.Character && !e.AddedByUser && FictionalEntity.ReadableLabel(e.Label) != null)
            .Select(e => (e.Id, e.Label)).OrderBy(p => p.Id).Take(512).ToArray();
        var selected = view.Story.IdentifiedEditions
            .Where(r => r.AssetId != Guid.Empty && visible.Contains(r.IdentityQid!) &&
                string.Equals(r.UniverseQid, universe, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(r => r.AssetId).Take(128).ToDictionary(r => r.AssetId, r => r.IdentityQid!);
        if (people.Length == 0 || selected.Count == 0)
        {
            return new([], null);
        }

        var signature = string.Join('|', people.Select(p => $"{p.Id:N}:{p.Label}"));
        var results = new List<Evidence>();
        var speakers = new RecordingSpeakers();
        long total = 0, covered = 0;
        foreach (var file in repository.Files(profile, selected.Keys.ToArray(), ct))
        {
            ct.ThrowIfCancellationRequested();
            var unrestricted = view.Level == SpoilerLevel.Everything;

            try
            {
                var book = Path.GetExtension(file.Path).Equals(".epub", StringComparison.OrdinalIgnoreCase);
                var source = new FileInfo(file.Path);
                if (!source.Exists || source.LinkTarget != null)
                {
                    continue;
                }

                var text = book || file.Track != null ? source : Transcript(file.Path);

                // Count only the same visible recordings the reader can use. Do not
                // reveal any hits or future character counts through this summary.
                if (text == null && file.Duration >= 32)
                {
                    total += file.Duration;
                    covered += new NarrationPlan(file.Duration).Covered(file.Samples);
                }
                if (!unrestricted && file.Progress <= 0)
                {
                    continue;
                }

                var through = Through(file, book, unrestricted);
                if (through < 0)
                {
                    continue;
                }

                if (text == null)
                {
                    if (file.Narration != null)
                    {
                        foreach (var hit in System.Text.Json.JsonSerializer.Deserialize<CharacterTextIndex.Hit[]>(file.Narration) ?? [])
                        {
                            if (hit.Mention <= through && people.Any(p => p.Id == hit.Person))
                            {
                                results.Add(new(hit.Person, selected[file.SelectedAssetId],
                                    speakers.Appears(file, hit, through)));
                            }
                        }
                    }
                    continue;
                }

                var key = (file.AssetId, file.Hash, text.FullName, text.Length, text.LastWriteTimeUtc, file.Track, signature);
                if (!cache.TryGetValue(key, out CharacterTextIndex.Hit[]? hits))
                {
                    await Scan.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        if (!cache.TryGetValue(key, out hits))
                        {
                            var index = new CharacterTextIndex(people);
                            if (book)
                            {
                                await ReadBookAsync(text.FullName, index, ct).ConfigureAwait(false);
                            }
                            else
                            {
                                var cues = file.Track is Guid track
                                    ? await subtitles.GetLinesAsync(track, ct).ConfigureAwait(false)
                                    : SubtitleLineParser.Parse(await File.ReadAllTextAsync(text.FullName, ct).ConfigureAwait(false));
                                foreach (var cue in cues.Where(c => c.StartMs >= 0 && c.EndMs > c.StartMs).OrderBy(c => c.EndMs))
                                {
                                    ct.ThrowIfCancellationRequested();
                                    index.Add(cue.Text, cue.EndMs, file.Track != null);
                                }
                            }

                            hits = index.Results();
                            cache.Set(key, hits, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10), Size = 1 });
                        }
                    }
                    finally
                    {
                        Scan.Release();
                    }
                }

                foreach (var hit in hits ?? [])
                {
                    if (hit.Mention <= through)
                    {
                        results.Add(new(hit.Person, selected[file.SelectedAssetId], hit.Appearance <= through));
                    }
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                logger.LogDebug("Skipped character evidence for {Asset} ({Error})", file.AssetId, ex.GetType().Name);
            }
        }

        var distinct = results.GroupBy(r => (r.Person, r.Work)).Select(g => g.First() with { Appears = g.Any(r => r.Appears) }).ToList();
        var enabled = settings.ReadingSyncSpeechEnabled && settings.AudioPackEnabled;
        if (total == 0 || (!enabled && covered == 0))
        {
            return new(distinct, null);
        }

        var state = covered == total ? "complete" : !enabled ? "off"
            : settings.ReadingSyncPaused ? "paused" : !inventory.AudioReady ? "model" : "pending";
        return new(distinct, new(covered, total, state));
    }

    // Each part must have independently reached its own cue. Never infer progress
    // from a later part or combine other recordings or copies of the same file.
    internal sealed class RecordingSpeakers
    {
        private readonly Dictionary<(Guid Selected, string Recording, Guid Person), Guid> _first = [];

        internal bool Appears(FileRow file, CharacterTextIndex.Hit hit, long through)
        {
            if (hit.Appearance <= through)
            {
                return true;
            }
            if (string.IsNullOrWhiteSpace(file.Recording) || hit.Speech is not long speech || speech > through)
            {
                return false;
            }
            var key = (file.SelectedAssetId, file.Recording, hit.Person);
            return !_first.TryAdd(key, file.AssetId) && _first[key] != file.AssetId;
        }
    }

    // A reader fraction is not a word offset. Only chapters before the saved CFI are complete.
    internal static long Through(FileRow row, bool book, bool unrestricted)
    {
        if (unrestricted || row.Progress >= 100)
        {
            return long.MaxValue;
        }
        if (row.Progress <= 0)
        {
            return -1;
        }
        if (book)
        {
            var match = Spine().Match(row.Cfi ?? "");
            return int.TryParse(match.Groups[1].Value, out var step) && step >= 2 && step % 2 == 0 ? step / 2 - 2 : -1;
        }
        return double.TryParse(row.Seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && seconds is > 0 and < 1000000 ? (long)(seconds * 1000) : -1;
    }

    private static async Task ReadBookAsync(string path, CharacterTextIndex index, CancellationToken ct)
    {
        using (var zip = ZipFile.OpenRead(path))
        {
            if (zip.Entries.Count > 4096 || zip.Entries.Sum(e => e.Length) > 67108864)
            {
                return;
            }
        }

        var book = await EpubReader.ReadBookAsync(path).ConfigureAwait(false);
        for (var i = 0; i < book.ReadingOrder.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(book.ReadingOrder[i].FileName);
            if (Supplement().IsMatch(name))
            {
                continue;
            }
            var html = book.ReadingOrder[i].Content ?? "";
            var start = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
            if (start >= 0)
            {
                var text = WebUtility.HtmlDecode(Tags().Replace(html[start..], " "));
                if (Preview().IsMatch(text.AsSpan(0, Math.Min(text.Length, 350))))
                {
                    // Front matter can advertise a preview at the end of this book.
                    if (i >= book.ReadingOrder.Count / 2)
                    {
                        break;
                    }
                    continue;
                }
                index.Add(text, i);
            }
        }
    }

    [GeneratedRegex(@"^epubcfi\(/6/(\d+)(?:\[|!)")]
    private static partial Regex Spine();

    [GeneratedRegex("teaser|excerpt|preview|sample[-_]?chapter|copyright|acknowledg|also[-_]?by|contents|newsletter|advert|^toc$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex Supplement();

    [GeneratedRegex("sneak peek|sample chapter|(?:an |this )?excerpt from|preview of|read on for", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex Preview();

    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex Tags();
}
