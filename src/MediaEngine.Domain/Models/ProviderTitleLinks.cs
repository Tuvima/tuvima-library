namespace MediaEngine.Domain.Models;

/// <summary>Provider-owned destinations for a single matched record.</summary>
public sealed record ProviderTitleLinks(string RecordId, string Source, IReadOnlyList<ProviderTitleLink> Links)
{
    public static bool TryReadField(string key, out string scope, out string kind, out string identityKey)
    {
        scope = kind = identityKey = string.Empty;
        var suffix = key.LastIndexOf("_links_", StringComparison.Ordinal);
        if (suffix < 1)
        {
            return false;
        }

        var owner = key[..suffix];
        var separator = owner.LastIndexOf('_');
        if (separator < 1)
        {
            return false;
        }

        scope = owner[(separator + 1)..];
        kind = key[(suffix + "_links_".Length)..];
        if (scope is not ("movie" or "show" or "episode" or "season") || kind is not ("trailer" or "website" or "related"))
        {
            return false;
        }

        identityKey = (scope is "movie" or "show" ? owner[..separator] : owner) + "_id";
        return true;
    }
}

public sealed record ProviderTitleLink(string Kind, string Url, string? Label, string? Language)
{
    // Known video hosts publish several watch URLs for the same case-sensitive video key.
    // Preserve the provider URLs in storage and group only the matching viewer actions.
    public static string DestinationKey(string kind, Uri uri)
    {
        if (kind != "trailer")
        {
            return uri.AbsoluteUri;
        }

        var path = uri.AbsolutePath.Trim('/');
        var host = uri.IdnHost.ToLowerInvariant();
        if (host == "youtu.be" && path.Length > 0 && !path.Contains('/'))
        {
            return "youtube:" + path;
        }

        if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com")
        {
            if (path == "watch")
            {
                foreach (var part in uri.Query.TrimStart('?').Split('&'))
                {
                    if (part.StartsWith("v=", StringComparison.Ordinal) && part.Length > 2)
                    {
                        return "youtube:" + part[2..];
                    }
                }
            }
            if (path.StartsWith("embed/", StringComparison.Ordinal) && path.Length > 6)
            {
                return "youtube:" + path[6..];
            }
        }
        return uri.AbsoluteUri;
    }
}
