using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MediaEngine.Application.Faces;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using Microsoft.ML.OnnxRuntime;
using SkiaSharp;

namespace MediaEngine.Application.Artwork;

/// <summary>Only managed local artwork enters this queue. Detail requests never wait for inference.</summary>
public sealed class HeroTitleIndex(IEntityAssetRepository assets, AssetPathService paths, ILogger<HeroTitleIndex> logger) : IHeroTitleQueue
{
    internal readonly record struct Request(Guid Owner, Guid Background, Guid Logo);
    internal sealed record Pair(string Scene, string Logo, string CacheFile);
    private readonly Channel<Request> _jobs = Channel.CreateBounded<Request>(new BoundedChannelOptions(256) { SingleReader = true });
    private readonly ConcurrentDictionary<Request, byte> _pending = new();

    public void Schedule(Guid owner) => Enqueue(new(owner, default, default));

    private void Enqueue(Request job)
    {
        if (_pending.TryAdd(job, 0) && !_jobs.Writer.TryWrite(job))
        {
            _pending.TryRemove(job, out _);
        }
    }

    internal async IAsyncEnumerable<Request> Jobs([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var job in _jobs.Reader.ReadAllAsync(ct))
        {
            _pending.TryRemove(job, out _);
            yield return job;
        }
    }

    internal async Task<Pair?> ResolveAsync(Request job, CancellationToken ct)
    {
        var scene = job.Owner == default
            ? await assets.FindByIdAsync(job.Background, ct)
            : await assets.GetPreferredAsync(job.Owner.ToString("D"), "Background", ct);
        if (scene?.AssetTypeValue != "Background") return null;
        var logo = job.Owner == default
            ? await assets.FindByIdAsync(job.Logo, ct)
            : await assets.GetPreferredAsync(job.Owner.ToString("D"), "Logo", ct);
        if (logo?.AssetTypeValue != "Logo") return null;
        return CreatePair(paths.DataRoot, scene, logo);
    }

    internal static Pair? CreatePair(string root, EntityAsset scene, EntityAsset logo)
    {
        if (string.IsNullOrWhiteSpace(scene.LocalImagePath) || string.IsNullOrWhiteSpace(logo.LocalImagePath)) return null;
        var a = new FileInfo(scene.LocalImagePath);
        var b = new FileInfo(logo.LocalImagePath);
        if (!a.Exists || !b.Exists || a.Length > 32 * 1024 * 1024 || b.Length > 16 * 1024 * 1024) return null;
        static string Stamp(Guid id, FileInfo file) => $"{id:N}|{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        string version = Stamp(scene.Id, a) + "|" + Stamp(logo.Id, b);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version)));
        return new(a.FullName, b.FullName, Path.Combine(root, "cache", "hero-titles-v2", hash[..2], hash + ".json"));
    }

    public async Task ApplyAsync(ArtworkSet artwork, CancellationToken ct)
    {
        // The rendered hero may be an episode still instead of the show's backdrop.
        var displayed = artwork.HeroArtwork.HasImage ? artwork.HeroArtwork.Url : artwork.BackdropUrl;
        if (!ArtworkCanonicalHelper.TryParseStoredArtworkId(displayed, out var scene) ||
            !ArtworkCanonicalHelper.TryParseStoredArtworkId(artwork.LogoUrl, out var logo)) return;
        var job = new Request(default, scene, logo);
        try
        {
            if (await ResolveAsync(job, ct) is not { } pair) return;
            if (File.Exists(pair.CacheFile))
            {
                artwork.EmbeddedTitle = JsonSerializer.Deserialize<HeroTitleRegion>(await File.ReadAllTextAsync(pair.CacheFile, ct));
                if (artwork.EmbeddedTitle is not null) return;
            }
            Enqueue(job);
        }
        catch (JsonException)
        {
            Enqueue(job);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Artwork analysis unavailable for {BackgroundId}", scene);
        }
    }
}

/// <summary>One bounded, low-parallelism inference session for the whole library.</summary>
public sealed class HeroTitleWorker(HeroTitleIndex index, FaceModelProvider runtime, ILogger<HeroTitleWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        InferenceSession? session = null;
        try
        {
            await foreach (var job in index.Jobs(stoppingToken))
            {
                try
                {
                    var pair = await index.ResolveAsync(job, stoppingToken);
                    if (pair is null) continue;
                    if (File.Exists(pair.CacheFile))
                    {
                        try
                        {
                            if (JsonSerializer.Deserialize<HeroTitleRegion>(await File.ReadAllTextAsync(pair.CacheFile, stoppingToken)) is not null)
                                continue;
                        }
                        catch (JsonException) { /* Rebuild an incomplete cache entry. */ }
                    }
                    if (session is null)
                    {
                        if (runtime.VerifiedRuntimePath is not { } library) continue;
                        OnnxFaceEngine.UseRuntime(library);
                        using var options = new SessionOptions { IntraOpNumThreads = 2 };
                        using var model = typeof(HeroTitleWorker).Assembly.GetManifestResourceStream("Tuvima.TitleDetector.onnx")!;
                        using var bytes = new MemoryStream();
                        await model.CopyToAsync(bytes, stoppingToken);
                        session = new InferenceSession(bytes.ToArray(), options);
                    }

                    var region = Analyze(session, pair, stoppingToken);
                    if (region is null || pair != await index.ResolveAsync(job, stoppingToken)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(pair.CacheFile)!);
                    var temp = pair.CacheFile + ".tmp";
                    await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(region), stoppingToken);
                    File.Move(temp, pair.CacheFile, true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not analyze a hero title. Keeping client fallback.");
                }
            }
        }
        finally
        {
            session?.Dispose();
        }
    }

    internal static HeroTitleRegion? Analyze(InferenceSession session, HeroTitleIndex.Pair pair, CancellationToken ct)
    {
        static SKBitmap? Load(string path)
        {
            using var codec = SKCodec.Create(path);
            if (codec == null || (long)codec.Info.Width * codec.Info.Height > 34000000) return null;
            return SKBitmap.Decode(codec);
        }
        using var scene = Load(pair.Scene);
        using var logo = Load(pair.Logo);
        if (scene is null || logo is null || scene.Width < scene.Height) return null;
        List<HeroTitleDetector.Region> Words(int width, int height, out byte[] pixels) =>
            HeroTitleDetector.Regions(HeroTitleDetector.TextMap(session, scene, width, height, out pixels), width, height);
        var fine = Words(HeroTitleDetector.FineWidth, HeroTitleDetector.FineHeight, out var pixels);
        var coarse = Words(320, 192, out _);
        var result = HeroTitleDetector.Choose(fine, coarse, HeroTitleDetector.MatchLogo(scene, logo, ct), pixels);
        return result is { } r ? new(r.X, r.Y, r.Width, r.Height) : new(0, 0, 0, 0);
    }
}
