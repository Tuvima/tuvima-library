using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Where the server's own home-network origins (for example <c>http://library.local:5016</c>) come from. The Engine supplies the one that reads its
/// network settings; there is no other single source, so later packets that learn of more addresses (the Dashboard's public address, the hidden
/// Tuvima address) add them here and nowhere else. Reading never makes a call.
/// </summary>
public interface ITuvimaIdReturnAddressSource
{
    /// <summary>Origins (scheme, host and port, no path) in the order they should be preferred. Those that are not valid return addresses are ignored.</summary>
    IReadOnlyList<string> GetOrigins();
}

public enum TuvimaIdReturnAddressOutcome
{
    /// <summary>Tuvima ID already holds exactly these addresses.</summary>
    Unchanged = 0,

    /// <summary>Tuvima ID was told the new addresses (204).</summary>
    Updated,

    ComingSoon,
    NotLinked,
    NeedsLinkAgain,
    UnlinkedByTuvimaId,
    ClockOff,

    /// <summary>Tuvima ID could not be reached, or sent an answer that cannot be used.</summary>
    Unreachable,

    /// <summary>Tuvima ID refused the addresses (<c>bad_redirect</c>).</summary>
    Rejected,
}

public sealed record TuvimaIdReturnAddressResult(TuvimaIdReturnAddressOutcome Outcome, IReadOnlyList<string> Registered)
{
    public bool Succeeded => Outcome is TuvimaIdReturnAddressOutcome.Unchanged or TuvimaIdReturnAddressOutcome.Updated;
}

public interface ITuvimaIdReturnAddressService
{
    /// <summary>The addresses to send when registering the server (empty when none is known).</summary>
    IReadOnlyList<string> AddressesForRegistration();

    /// <summary>
    /// Makes Tuvima ID's list match this server's current home-network addresses: reads what Tuvima ID holds once per change, and sends a
    /// <c>PATCH api/servers/me</c> only when they differ. While unlinked nothing is sent. Starting a sign-in calls this first, so the list is
    /// current whenever it is used; the Tuvima ID code starts no background work of its own, so a later packet's scheduled changes-feed look may
    /// call it too.
    /// </summary>
    Task<TuvimaIdReturnAddressResult> SyncAsync(CancellationToken ct = default);

    /// <summary>
    /// The registered return address for a browser that reached this server at <paramref name="origin"/>: brings the list up to date first when the
    /// addresses changed. <see cref="TuvimaIdReturnAddressChoice.Address"/> is null (and <see cref="TuvimaIdReturnAddressChoice.Failure"/> says why) when none fits.
    /// </summary>
    Task<TuvimaIdReturnAddressChoice> ChooseAsync(string? origin, CancellationToken ct = default);
}

public sealed record TuvimaIdReturnAddressChoice(string? Address, TuvimaIdReturnAddressOutcome? Failure, bool NotRegistered)
{
    public static TuvimaIdReturnAddressChoice Chosen(string address) => new(address, null, false);
}
