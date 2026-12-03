namespace MediaEngine.Application.Networking;

/// <summary>
/// The server's address as Tuvima ID gives it: the unlisted <c>&lt;label&gt;.library.tuvima.app</c> name, the outside check's verdict and the
/// check word the outside check asks for. Library only asks; Tuvima never carries video. Nothing is sent while unlinked or not configured.
/// </summary>
public interface ITuvimaAddressService
{
    /// <summary>The address as last read (no call), or null when none has been read yet.</summary>
    TuvimaAddress? Known { get; }

    /// <summary>Reads the address now (<c>GET api/servers/me/address</c>).</summary>
    Task<TuvimaAddressResult> GetAsync(CancellationToken ct);

    /// <summary>Tells Tuvima ID the owner turned away access on (with the outside port) or off (<c>PUT api/servers/me/remote-access</c>).</summary>
    Task<TuvimaAddressResult> SetRemoteAccessAsync(bool enabled, int? directPort, CancellationToken ct);

    /// <summary>Asks for a fresh check word the outside check will request from this server (<c>POST api/servers/me/probe</c>); null when none came.</summary>
    Task<(string? Token, TuvimaAddressResult Result)> RequestProbeTokenAsync(CancellationToken ct);
}
