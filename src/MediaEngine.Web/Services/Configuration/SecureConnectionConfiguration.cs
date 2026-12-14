using MediaEngine.Domain.Services.ServerCertificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace MediaEngine.Web.Services.Configuration;

/// <summary>
/// How the Dashboard's built-in secure (HTTPS) connection picks its certificate: the one in the protected key folder, with the
/// certificates above it, looked up on every connection so a replaced certificate is used straight away without a restart.
/// </summary>
public static class SecureConnectionConfiguration
{
    public static void Apply(HttpsConnectionAdapterOptions https, ServerCertificateProvider certificates)
    {
        ArgumentNullException.ThrowIfNull(https);
        ArgumentNullException.ThrowIfNull(certificates);
        // The selector keeps Kestrel willing to open an https address before any certificate exists; with none installed a
        // connection simply fails to start.
        https.ServerCertificateSelector = (_, _) => certificates.SelectLeaf();
        https.OnAuthenticate = (_, ssl) =>
        {
            // One source of the certificate per connection: replace what the selector set with the full chain.
            if (certificates.Current is { } bundle)
            {
                ssl.ServerCertificateSelectionCallback = null;
                ssl.ServerCertificate = null;
                ssl.ServerCertificateContext = bundle.Context;
            }
        };
    }
}
