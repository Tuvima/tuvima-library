using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;
using Microsoft.Net.Http.Headers;

namespace MediaEngine.Api.Http;

internal static class KoboExchange
{
    internal static bool Paired(HttpContext http) =>
        http.User.HasClaim(TuvimaClaimTypes.AuthenticationMethod, "opds") &&
        http.User.HasClaim(TuvimaClaimTypes.ClientVersion, "kobo-1") &&
        http.User.HasClaim(TuvimaClaimTypes.Scope, ClientApiScopes.ProgressWrite);

    private static bool Unsupported(Exception ex) => ex is InvalidDataException or IOException or XmlException or
        InvalidOperationException or ArgumentException or OverflowException or UnauthorizedAccessException;

    internal static async Task<IResult> DeliverAsync(HttpContext http, DisplayWorkRow row,
        IMediaAssetRepository assets, CancellationToken ct)
    {
        var services = http.RequestServices;
        var authority = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        var asset = await assets.FindByIdAsync(row.AssetId, ct);
        if (authority.DeviceId is not { } device || authority.ActiveProfileId is not { } profile ||
            asset is null || !Path.IsPathFullyQualified(asset.FilePathRoot) ||
            !Path.GetExtension(asset.FilePathRoot).Equals(".epub", StringComparison.OrdinalIgnoreCase) ||
            (await services.GetRequiredService<ReaderShelfAccess>().SelectedAsync(authority, ct))?.Contains(row.AssetId) != true)
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }

        try
        {
            await using var original = File.OpenRead(asset.FilePathRoot);
            if (original.Length > EpubMetadataTagger.DeliveryLimit)
            {
                return ApiErrors.Unprocessable("Publication too large for a Kobo copy.");
            }

            if ((await new AssetHasher().ComputeAsync(asset.FilePathRoot, ct)).Hex != asset.ContentHash)
            {
                return ApiErrors.Conflict("Publication changed.");
            }

            var originalHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(original, ct));
            var copy = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            http.Response.RegisterForDispose(copy);
            KoReaderEpubPoint.KoboSpine(original, copy, ct);
            copy.Position = 0;
            var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(copy, ct));
            copy.Position = 0;
            var repo = services.GetRequiredService<ReaderDeliveryRepository>();
            var delivery = new ReaderDelivery(device, profile, digest[..32], row.AssetId, asset.ContentHash, digest)
            {
                SourceFullHash = originalHash,
                LocatorMapping = ReaderDelivery.EpubSameSpine,
            };
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers["X-Tuvima-Kobo"] = "1";
            http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
            var result = Results.File(new PairedReaderStream(copy, repo, device, profile), "application/epub+zip",
                entityTag: new EntityTagHeaderValue($"\"{digest}\""), enableRangeProcessing: true);
            return new KoReaderHttpHandler.Acquisition(result, repo, delivery);
        }
        catch (Exception ex) when (Unsupported(ex))
        {
            return ApiErrors.Unprocessable("Cannot prepare this EPUB for Kobo.");
        }
    }

    internal sealed record Mark(string Id, string? Text, string? Note, string? Color, string? File,
        string? Start, int StartChar, string? End, int EndChar);
    internal sealed record Update(string? Chapter, string? Span, double? Percent, bool Finished, Mark[]? Marks);

    internal static async Task<IResult> SyncAsync(Guid assetId, string digest, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var authority = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        if (!Paired(http) || authority.DeviceId is not { } device || authority.ActiveProfileId is not { } profile ||
            digest.Length != 64 || !digest.All(Uri.IsHexDigit) ||
            (await services.GetRequiredService<ReaderShelfAccess>().SelectedAsync(authority, ct))?.Contains(assetId) != true)
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }

        var repo = services.GetRequiredService<ReaderDeliveryRepository>();
        var delivery = repo.Find(device, profile, digest[..32]);
        if (delivery == null || delivery.AssetId != assetId || delivery.FullHash != digest)
        {
            return Results.NoContent();
        }

        var asset = await services.GetRequiredService<IMediaAssetRepository>().FindByIdAsync(assetId, ct);
        var row = (await services.GetRequiredService<IViewerAccessService>().GetVisibleWorksAsync(ct))
            .FirstOrDefault(x => x.AssetId == assetId && DisplayMediaRules.IsReadKind(x.MediaType));
        if (row == null || asset is null || asset.ContentHash != delivery.ContentHash ||
            !Path.IsPathFullyQualified(asset.FilePathRoot) ||
            await services.GetRequiredService<CatalogueResourceAuthorizationService>().IsVaultItemAsync(row.WorkId, ct))
        {
            return ApiErrors.NotFound("Publication unavailable.");
        }

        try
        {
            await using var original = File.OpenRead(asset.FilePathRoot);
            if (original.Length > EpubMetadataTagger.DeliveryLimit ||
                !delivery.MatchesSource(Convert.ToHexStringLower(await SHA256.HashDataAsync(original, ct)), ".epub"))
            {
                return ApiErrors.Conflict("Refresh the selected edition.");
            }

            var anchors = KoReaderEpubPoint.KoboSpine(original, null, ct);
            var notebook = services.GetRequiredService<NotebookService>();
            var source = new NotebookSource(assetId, row.WorkId, row.Title, "book", []);
            var prefix = $"{device:N}:{digest}:";
            if (HttpMethods.IsPut(http.Request.Method))
            {
                if (http.Request.ContentLength is null or <= 0 or > 262144 || !http.Request.HasJsonContentType())
                {
                    return ApiErrors.BadRequest("Invalid update.");
                }

                var change = await http.Request.ReadFromJsonAsync<Update>(cancellationToken: ct);
                if (change?.Marks is { Length: > 0 and <= 100 } marks)
                {
                    var saves = new List<NotebookSave>();
                    foreach (var mark in marks)
                    {
                        if (mark is null || mark.Id is not { Length: > 0 and <= 100 } || mark.Id.Any(char.IsControl))
                        {
                            return ApiErrors.BadRequest("Invalid annotation.");
                        }

                        var cfi = Range(anchors, mark);
                        var reference = JsonSerializer.Serialize(mark with { Text = null, Note = null });
                        saves.Add(new("text", cfi == null ? null : new NotebookPosition(Cfi: cfi),
                            Excerpt: mark.Text, Source: "Kobo", ExternalId: prefix + mark.Id, Reference: reference,
                            ContentHash: asset.ContentHash, Details: new(Note: mark.Note, Color: mark.Color)));
                    }
                    var result = await notebook.AddAsync(profile, assetId, new(asset.ContentHash, saves.ToArray()), ct);
                    if (result.Status != NotebookWriteStatus.Saved)
                    {
                        return ApiErrors.Conflict("Review annotations in Library.");
                    }
                }
                else if (change is { Marks: null, Percent: >= 0 and <= 100 } &&
                         anchors.SingleOrDefault(a => a.Chapter == change.Chapter && a.Id == change.Span) is { } anchor)
                {
                    var now = DateTimeOffset.UtcNow;
                    var point = anchor.Point;
                    if (!await repo.PushAsync(delivery, point + (change.Finished ? ":finished" : ""), new UserState
                    {
                        UserId = profile,
                        AssetId = assetId,
                        ContentHash = asset.ContentHash,
                        ProgressPct = change.Finished ? 100 : Math.Min(99.99, change.Percent.Value),
                        LastAccessed = now,
                        ExtendedProperties = new()
                        {
                            ["cfi"] = point,
                            ["reader"] = "foliate",
                            ["media_kind"] = "reading",
                            ["reader_session_id"] = $"kobo:{device:N}:{now.UtcTicks}",
                        },
                    }, ct))
                    {
                        return ApiErrors.Conflict("Refresh the selected edition.");
                    }

                    await services.GetRequiredService<ReaderShelfRepository>().MarkExchangeAsync(device, profile, true, now, ct);
                }
                else
                {
                    return ApiErrors.Unprocessable("An exact reading location is required.");
                }

                return Results.Ok(new { saved = true });
            }

            var state = await services.GetRequiredService<IUserStateStore>().GetAsync(profile, assetId, ct);
            var cfiValue = state?.ExtendedProperties.GetValueOrDefault("cfi");
            var place = state?.ContentHash == asset.ContentHash && cfiValue != null ? Locate(anchors, cfiValue) : null;
            var view = await notebook.ReadAsync(profile, [source], ct);
            var notes = view.Items.Where(i => i.OriginalHash == asset.ContentHash && i.Original.Source == "Kobo" &&
                i.Original.ExternalId?.StartsWith(prefix, StringComparison.Ordinal) == true && i.Original.Reference != null)
                .DistinctBy(i => i.Original.ExternalId).Select(i => new
                {
                    mark = JsonSerializer.Deserialize<Mark>(i.Original.Reference!)! with
                    { Note = i.Details.Note, Color = i.Details.Color, Text = i.Original.Excerpt },
                    saved = i.SavedAt,
                    revision = i.Revision,
                }).ToArray();
            return Results.Ok(new
            {
                position = place == null || repo.Pending(delivery) ? null : new
                {
                    chapter = place.Chapter,
                    span = place.Id,
                    percent = state!.ProgressPct,
                    updated = state.LastAccessed,
                },
                notes,
            });
        }
        catch (JsonException) { return ApiErrors.BadRequest("Invalid update."); }
        catch (Exception ex) when (Unsupported(ex)) { return ApiErrors.Unprocessable("Cannot verify the edition."); }
    }

    private static KoboAnchor? Locate(List<KoboAnchor> anchors, string cfi)
    {
        if (!cfi.StartsWith("epubcfi(", StringComparison.Ordinal) || !cfi.EndsWith(')') || cfi.Contains(','))
        {
            return null;
        }

        var path = cfi[8..^1];
        var open = path.IndexOf('[');
        if (open >= 0)
        {
            var close = path.IndexOf(']');
            if (close <= open || close + 1 != path.IndexOf('!') ||
                !anchors.Any(a => a.SpineId == path[(open + 1)..close] &&
                    a.Path.StartsWith(path[..open] + "!", StringComparison.Ordinal)))
            {
                return null;
            }

            path = path.Remove(open, close - open + 1);
        }
        var colon = path.LastIndexOf(':');
        if (!path.Contains("!/4/", StringComparison.Ordinal))
        {
            return null;
        }

        if (colon < 0)
        {
            return anchors.FirstOrDefault(a => a.Path.StartsWith(path + "/", StringComparison.Ordinal));
        }

        return int.TryParse(path[(colon + 1)..], out var offset)
            ? anchors.FirstOrDefault(a => a.Path == path[..colon] && a.ValidOffset(offset)) : null;
    }

    private static string? Range(List<KoboAnchor> anchors, Mark mark)
    {
        var file = anchors.FirstOrDefault(a => a.File == mark.File || a.Chapter == mark.File)?.File;
        if (file == null || anchors.Any(a => (a.Chapter == mark.File || a.File == mark.File) && a.File != file))
        {
            return null;
        }

        var start = anchors.FindIndex(a => a.File == file && a.Id == mark.Start);
        var end = anchors.FindIndex(a => a.File == file && a.Id == mark.End);
        if (start < 0 || end < start || !anchors[start].ValidOffset(mark.StartChar) || !anchors[end].ValidOffset(mark.EndChar) ||
            (start == end && mark.EndChar <= mark.StartChar))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(mark.Text))
        {
            var quote = new System.Text.StringBuilder();
            for (var index = start; index <= end; index++)
            {
                var run = anchors[index].Text;
                var from = index == start ? mark.StartChar : 0;
                var until = index == end ? mark.EndChar : run.Length;
                if (quote.Length + until - from > 8192)
                {
                    return null;
                }

                quote.Append(run, from, until - from);
            }
            if (!string.Equals(quote.ToString().Trim(), mark.Text.Trim(), StringComparison.Ordinal))
            {
                return null;
            }
        }
        var left = anchors[start].Path.Split('/');
        var right = anchors[end].Path.Split('/');
        var same = 0;
        while (same < Math.Min(left.Length, right.Length) - 1 && left[same] == right[same])
        {
            same++;
        }

        return $"epubcfi({string.Join('/', left.Take(same))},/{string.Join('/', left.Skip(same))}:{mark.StartChar},/{string.Join('/', right.Skip(same))}:{mark.EndChar})";
    }
}
