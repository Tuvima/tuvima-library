using MediaEngine.Application.Services;

namespace MediaEngine.Application.TuvimaId;

/// <summary>Reads the Tuvima ID address and client id from the configuration provider.</summary>
public sealed class TuvimaIdAddress(TuvimaIdConfigurationProvider configuration) : ITuvimaIdAddress
{
    public (string Address, string ClientId)? Current =>
        configuration.Current is { IsEnabled: true } current && current.IssuerOrNull() is { } address
            ? (address.AbsoluteUri, current.ClientId)
            : null;
}
