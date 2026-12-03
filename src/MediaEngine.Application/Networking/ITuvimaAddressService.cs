namespace MediaEngine.Application.Networking;

/// <summary>What Tuvima ID says about the server's address (contract section 8, <c>GET api/servers/me/address</c>).</summary>
public sealed record TuvimaAddress(
    string? Hostname,
    string? PublicUrl,
    string Mode,
    DateTimeOffset? CheckedAt,
    string? CertificateStatus,
    DateTimeOffset? CertificateNotAfter)
{
    public const string ModeDirect = "direct";
    public const string ModeIntroductions = "introductions";
    public const string ModeOff = "off";

    public bool IsDirect => string.Equals(Mode, ModeDirect, StringComparison.OrdinalIgnoreCase);
}

public enum TuvimaAddressOutcome
{
    Ok,
    NotConfigured,
    NotLinked,
    PlanRequired,

    /// <summary>Tuvima ID could not be reached or sent an answer that cannot be used. Home use is unaffected.</summary>
    Offline,
}

public sealed record TuvimaAddressResult(TuvimaAddressOutcome Outcome, TuvimaAddress? Address = null, string? Reason = null)
{
    public bool Succeeded => Outcome == TuvimaAddressOutcome.Ok;
}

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
