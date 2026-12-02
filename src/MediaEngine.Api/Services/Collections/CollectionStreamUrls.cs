using MediaEngine.Api.Services.Display;
using MediaEngine.Application.Display;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using static MediaEngine.Api.Services.Collections.CollectionResponseFormatting;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// The managed stream addresses of a Work's artwork for the collection group reads. A provider's own web link never reaches the
/// browser: the file's artwork route serves the Engine's copy, and a Work with no file shows nothing rather than the web link.
/// </summary>
internal static class CollectionStreamUrls
{
    public static string? BuildCoverStreamUrl(Work? w, Guid? assetId = null)
    {
        return BuildArtworkStreamUrl(
            w,
            "cover",
            MetadataFieldConstants.CoverState,
            assetId,
            MetadataFieldConstants.CoverUrl,
            MetadataFieldConstants.Cover);
    }

    public static string? BuildBackgroundStreamUrl(Work? w, Guid? assetId = null)
    {
        return BuildArtworkStreamUrl(
            w,
            "background",
            "background_state",
            assetId,
            "background",
            "background_url");
    }

    public static string? BuildLogoStreamUrl(Work? w, Guid? assetId = null)
    {
        return BuildArtworkStreamUrl(
            w,
            "logo",
            "logo_state",
            assetId,
            "logo",
            "logo_url");
    }

    private static string? BuildArtworkStreamUrl(
        Work? work,
        string streamKind,
        string stateKey,
        Guid? fallbackAssetId,
        params string[] valueKeys)
    {
        if (work is null)
        {
            return null;
        }

        var value = FirstCanonicalValue(work, valueKeys);
        var state = FirstCanonicalValue(work, stateKey);
        var assetId = fallbackAssetId.GetValueOrDefault();
        if (assetId == Guid.Empty)
        {
            assetId = FirstOwnedAssetId(work);
        }

        return assetId != Guid.Empty
            ? DisplayArtworkUrlResolver.Resolve(value, assetId, streamKind, state)
            : SuppressExternalProviderArtworkUrl(value);
    }

    private static Guid FirstOwnedAssetId(Work work) =>
        work.Editions
            .SelectMany(edition => edition.MediaAssets)
            .Select(asset => asset.Id)
            .FirstOrDefault(id => id != Guid.Empty);

    private static string? SuppressExternalProviderArtworkUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
               && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            ? null
            : value;
    }
}
