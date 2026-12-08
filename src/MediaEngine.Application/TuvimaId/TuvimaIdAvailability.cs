using MediaEngine.Application.Services;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// What the Dashboard may offer about Tuvima ID, read from what this server already holds (spec tuvima-id-sign-in, ID-WP6; contract section 10). Reading this
/// never calls Tuvima ID and never carries a key, token, address or private id.
/// </summary>
public interface ITuvimaIdAvailability
{
    /// <summary>The sign-in page's question: is "Sign in with Tuvima ID" on? Needs no person.</summary>
    Task<TuvimaIdSignInAvailability> GetSignInAsync(CancellationToken ct = default);
}

/// <summary>
/// Tuvima ID sign-in is available when the server is linked and still holds its key, and the plan it last proved is active or in grace and allows
/// <c>sign_in</c> (<see cref="TuvimaIdPlanFacts.IdSignInAvailable"/>). When it is available but the last contact with Tuvima ID failed, the notice says so
/// (the button is shown switched off, contract 10). Not linked, paused, suspended or "can't check" all read as not available, with nothing more said here.
/// </summary>
public sealed class TuvimaIdAvailability(ITuvimaIdLinkService links, ITuvimaIdPlan plan, ITuvimaIdSync sync) : ITuvimaIdAvailability
{
    public async Task<TuvimaIdSignInAvailability> GetSignInAsync(CancellationToken ct = default)
    {
        var status = await links.GetStatusAsync(ct).ConfigureAwait(false);
        if (status.State != TuvimaIdLinkStates.Linked || !status.HasKey)
        {
            return new TuvimaIdSignInAvailability();
        }

        var facts = await plan.GetAsync(ct).ConfigureAwait(false);
        return facts.IdSignInAvailable
            ? new TuvimaIdSignInAvailability
            {
                Available = true,
                Notice = sync.Health.Unreachable ? TuvimaIdAvailabilityNotices.Unreachable : null,
            }
            : new TuvimaIdSignInAvailability();
    }
}
