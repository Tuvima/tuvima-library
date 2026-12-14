using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Services;

/// <summary>
/// Whether this server can offer Tuvima ID sign-in. Reads only local state and never returns keys,
/// tokens, addresses or private identities. See the self-hosted apps contract, section 10.
/// </summary>
public interface ITuvimaIdAvailability
{
    Task<TuvimaIdSignInAvailability> GetSignInAsync(CancellationToken ct = default);
}
