using System.Globalization;
using System.Text.Json;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService
{
    internal static (LensRequest Request, LensPosition Label)? ResolvePosition(
        PrivateWorldStore store, WorldFile file, LensRequest request)
    {
        // Construct a new boundary. Never combine a prior percentage, caption clock or locator
        // with a coarse lookup. In particular a chapter number cannot imply a scene or word.
        var clean = new LensRequest(request.Profile, Reveal: request.Reveal, Recall: request.Recall,
            Selection: request.Selection, IncludePassages: request.IncludePassages, Source: request.Source);
        if (request.Source is { Number: > 0 and <= 100000 } source)
        {
            return source.Kind switch
            {
                "chapter" when file.Media is "Books" or "Audiobooks" => (clean, new("chapter", source.Number)),
                "page" when file.Media is "Books" or "Comics" => (clean with { Page = source.Number }, new("page", source.Number)),
                "episode" when file.Media == "TV" && store.IsEpisode(file, source.Number.Value) => (clean, new("episode", source.Number)),
                _ => null
            };
        }
        if (request.Source is not { Kind: "confirmed", Number: null })
        {
            return null;
        }

        var (device, ticks, percent, json) = store.Confirmed(file, request.Profile);
        if (string.IsNullOrWhiteSpace(device) || ticks <= 0 || ticks > DateTimeOffset.UtcNow.UtcTicks ||
            percent is not (>= 0 and <= 100) || string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        Dictionary<string, string>? props;
        try { props = JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (JsonException) { return null; }
        if (props == null)
        {
            return null;
        }

        var recorded = new DateTimeOffset(ticks, TimeSpan.Zero);
        clean = clean with { Percent = percent };
        if (file.Media is "Books" or "Comics")
        {
            if (file.Media == "Books" && props.GetValueOrDefault("cfi") is { } cfi &&
                TextOrder(cfi, false) != null && ReaderLocation.TryParse(cfi) is { } place)
            {
                return (clean with { Locator = cfi }, new("chapter", place.Chapter + 1, device, recorded, Percent: percent));
            }

            if (int.TryParse(props.GetValueOrDefault("page") ?? props.GetValueOrDefault("last_page_read"), out var page)
                && page is >= 1 and <= PageLocator.MaximumPage)
            {
                return (clean with { Page = page }, new("page", page, device, recorded, Percent: percent));
            }

            return null;
        }
        if (double.TryParse(props.GetValueOrDefault("position_seconds"), CultureInfo.InvariantCulture, out var seconds)
            && double.IsFinite(seconds) && seconds >= 0)
        {
            return (clean with { Seconds = seconds }, new("time", null, device, recorded, seconds, percent));
        }

        return null;
    }
}
