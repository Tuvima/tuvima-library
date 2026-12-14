using System.Net;
using MediaEngine.Web.Services.Configuration;

namespace MediaEngine.Web.Services.Settings;

/// <summary>
/// Offers the platform store after the browser form. Never send invitation credentials through a custom URI scheme.
/// </summary>
public static class InviteAppHandoff
{
    /// <summary>The store for the visitor's phone, or null when it is not an iPhone, iPad or Android phone, or that store is not published yet.</summary>
    public static (string Name, string Address)? StoreFor(string? userAgent, AppStoreLinks links)
    {
        var agent = userAgent ?? string.Empty;
        if (agent.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || agent.Contains("iPad", StringComparison.OrdinalIgnoreCase))
        {
            return IsWebAddress(links.AppStore) ? ("App Store", links.AppStore) : null;
        }

        if (agent.Contains("Android", StringComparison.OrdinalIgnoreCase))
        {
            return IsWebAddress(links.GooglePlay) ? ("Google Play", links.GooglePlay) : null;
        }

        return null;
    }

    public static string Render(string? userAgent, AppStoreLinks links) =>
        StoreFor(userAgent, links) is { } store
            ? $"<p class=\"supporting\">After you finish here, you can <a href=\"{WebUtility.HtmlEncode(store.Address)}\" rel=\"noreferrer\" data-invite-store>get the Library app from {WebUtility.HtmlEncode(store.Name)}</a>.</p>"
            : string.Empty;

    private static bool IsWebAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
