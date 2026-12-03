using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// What the Dashboard may offer about Tuvima ID, read from what this server already holds (spec tuvima-id-sign-in, ID-WP6; contract section 10). Reading this
/// never calls Tuvima ID and never carries a key, token, address or private id.
/// </summary>
public interface ITuvimaIdAvailability
{
    /// <summary>The sign-in page's question: is "Sign in with Tuvima ID" on? Needs no person.</summary>
    Task<TuvimaIdSignInAvailability> GetSignInAsync(CancellationToken ct = default);

    /// <summary>The same, plus whether this person is linked and the plan-ending notice when they have to be told (told once, then <see cref="MarkLapseNoticeShownAsync"/>).</summary>
    Task<TuvimaIdAccountResponse> GetForAccountAsync(Guid accountId, CancellationToken ct = default);

    /// <summary>The person has been told about the plan ending, so it is not shown again until the next lapse.</summary>
    Task MarkLapseNoticeShownAsync(Guid accountId, CancellationToken ct = default);
}

/// <summary>
/// Tuvima ID sign-in is available when the server is linked and still holds its key, and the plan it last proved is active or in grace and allows
/// <c>sign_in</c> (<see cref="TuvimaIdPlanFacts.IdSignInAvailable"/>). When it is available but the last contact with Tuvima ID failed, the notice says so
/// (the button is shown switched off, contract 10). Not linked, paused, suspended or "can't check" all read as not available, with nothing more said here.
/// </summary>
public sealed class TuvimaIdAvailability(
    ITuvimaIdLinkService links,
    ITuvimaIdPlan plan,
    ITuvimaIdPeopleRepository people,
    ITuvimaIdSync sync) : ITuvimaIdAvailability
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

    public async Task<TuvimaIdAccountResponse> GetForAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        var response = new TuvimaIdAccountResponse { SignIn = await GetSignInAsync(ct).ConfigureAwait(false) };
        response.Linked = (await people.GetForAccountAsync(accountId, ct).ConfigureAwait(false)).Count > 0;
        if (!response.Linked)
        {
            return response;
        }

        var notice = await plan.GetLapseNoticeAsync(accountId, ct).ConfigureAwait(false);
        if (notice.ShouldTell)
        {
            var facts = await plan.GetAsync(ct).ConfigureAwait(false);
            response.LapseNotice = new TuvimaIdLapseNoticeResponse
            {
                State = facts.State switch
                {
                    TuvimaIdPlanState.Paused => TuvimaIdLapseStates.Paused,
                    TuvimaIdPlanState.Suspended => TuvimaIdLapseStates.Suspended,
                    _ => TuvimaIdLapseStates.Grace,
                },
                PausesOn = facts.GraceUntil,
            };
        }

        return response;
    }

    public Task MarkLapseNoticeShownAsync(Guid accountId, CancellationToken ct = default) =>
        plan.MarkLapseNoticeShownAsync(accountId, ct);
}
