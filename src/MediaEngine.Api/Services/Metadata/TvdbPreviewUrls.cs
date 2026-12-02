using Microsoft.Extensions.Caching.Memory;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>One cached TheTVDB image address waiting behind a short-lived preview token.</summary>
internal sealed record TvdbPreviewEntry(Guid EntityId, Guid OwnerWorkId, string SourceUrl);

/// <summary>
/// Makes and checks the preview addresses for TheTVDB images, moved out of <c>MetadataEndpoints.TvdbMatching.cs</c> unchanged
/// (health pass WP19). Only TheTVDB's own image hosts are accepted.
/// </summary>
internal static class TvdbPreviewUrls
{
    internal static string? CreateTvdbPreviewUrl(IMemoryCache cache, Guid entityId,
        Guid ownerId, string? sourceUrl)
    {
        if (!TryNormalizeTvdbImageUrl(sourceUrl, out var source))
        {
            return null;
        }
        var token = Guid.NewGuid().ToString("N");
        cache.Set($"tvdb-preview:{token}", new TvdbPreviewEntry(entityId, ownerId, source.ToString()),
            TimeSpan.FromMinutes(15));
        return $"/metadata/{entityId}/tvdb-match/previews/{token}";
    }

    internal static bool TryNormalizeTvdbImageUrl(string? sourceUrl, out Uri source)
    {
        source = null!;
        if (string.IsNullOrWhiteSpace(sourceUrl) || sourceUrl.Any(char.IsControl))
        {
            return false;
        }

        var trimmed = sourceUrl.Trim();
        string rawPath;
        if (trimmed.StartsWith("/banners/", StringComparison.Ordinal))
        {
            if (trimmed.StartsWith("//", StringComparison.Ordinal)
                || trimmed.Contains('\\')
                || trimmed.Contains('?')
                || trimmed.Contains('#'))
            {
                return false;
            }
            rawPath = trimmed;
        }
        else
        {
            var schemeDelimiter = trimmed.IndexOf("://", StringComparison.Ordinal);
            if (schemeDelimiter <= 0)
            {
                return false;
            }
            var pathStart = trimmed.IndexOf('/', schemeDelimiter + 3);
            rawPath = pathStart < 0 ? "/" : trimmed[pathStart..];
            var queryStart = rawPath.IndexOfAny(['?', '#']);
            if (queryStart >= 0)
            {
                rawPath = rawPath[..queryStart];
            }
        }

        if (HasTvdbPathTraversal(rawPath))
        {
            return false;
        }

        Uri? normalized;
        if (trimmed.StartsWith("/banners/", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate($"https://artworks.thetvdb.com{trimmed}", UriKind.Absolute, out normalized))
            {
                return false;
            }
        }
        else if (!Uri.TryCreate(trimmed, UriKind.Absolute, out normalized))
        {
            return false;
        }

        source = normalized;
        return source.Scheme == Uri.UriSchemeHttps
            && source.IsDefaultPort
            && string.IsNullOrEmpty(source.UserInfo)
            && (source.Host.Equals("thetvdb.com", StringComparison.OrdinalIgnoreCase)
                || source.Host.EndsWith(".thetvdb.com", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool HasTvdbPathTraversal(string rawPath)
    {
        var decoded = rawPath;
        try
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var next = Uri.UnescapeDataString(decoded);
                if (string.Equals(next, decoded, StringComparison.Ordinal))
                {
                    break;
                }
                decoded = next;
            }
        }
        catch (UriFormatException)
        {
            return true;
        }

        if (decoded.Contains('\\'))
        {
            return true;
        }
        return decoded.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment is "." or "..");
    }
}
