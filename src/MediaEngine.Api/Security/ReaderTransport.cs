using System.Net;

namespace MediaEngine.Api.Security;

/// <summary>
/// Reader passwords require HTTPS outside the in-process host's local proxy hop.
/// This only constrains transport. The handler still requires a valid device credential on every request.
/// </summary>
internal static class ReaderTransport
{
    public static bool AcceptsCredentials(HttpContext context) =>
        context.Request.IsHttps ||
        context.Connection.RemoteIpAddress is { } peer && IPAddress.IsLoopback(peer);
}
