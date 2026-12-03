using MediaEngine.Api.Security;
using MediaEngine.Application.LiveTv;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Turns the signed-in request into the <see cref="LiveTvCaller"/> the Live TV services work with: the profile acting, whether it is an
/// administrator or a Kids profile, and its content limit for the Watch area as a yes or no for a broadcast rating (spec live-tv-and-dvr D8,
/// D10). Only a person acts on Live TV; an application with no profile is refused.
/// </summary>
internal sealed class LiveTvCallerResolver(IRequestAuthorityResolver authorities, IProfileRepository profiles, IProfileContentLimitRepository contentLimits)
{
    public async Task<LiveTvCaller> ResolveAsync(HttpContext http, CancellationToken ct) =>
        await FromAuthorityAsync(await authorities.ResolveAsync(http, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    /// <summary>The caller for an authority already resolved (a grant on a stream piece carries one).</summary>
    public async Task<LiveTvCaller> FromAuthorityAsync(RequestAuthority authority, CancellationToken ct)
    {
        if (!authority.IsAuthenticated || !authority.HasHumanContext || authority.ActiveProfileId is not { } profileId)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.Forbidden, "Live TV is for a person signed in to a profile.");
        }

        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false)
            ?? throw new LiveTvRefusedException(LiveTvRefusal.Forbidden, "That profile was not found.");
        var isAdministrator = authority.IsEffectiveAdministrator;
        var limit = isAdministrator
            ? ProfileContentLimit.Unrestricted
            : await contentLimits.GetAsync(profileId, ct).ConfigureAwait(false);
        Func<string?, bool>? allows = limit.IsUnrestricted
            ? null
            : rating => ProfileContentLimits.Allows(limit.Settings.WatchLevel, limit.Settings.ShowUnrated, rating);
        return new LiveTvCaller(profileId, profile.DisplayName, isAdministrator, profile.IsKidsProfile || limit.IsKid, allows);
    }

    /// <summary>
    /// Who owns a stream piece being asked for, from the grant's authority and nothing else: it is read for every piece, so it does not look
    /// anything up. Null when the grant is not a person's.
    /// </summary>
    public static LiveTvCaller? ForPiece(RequestAuthority authority) =>
        authority is { IsAuthenticated: true, HasHumanContext: true, ActiveProfileId: { } profileId }
            ? new LiveTvCaller(profileId, string.Empty, authority.IsEffectiveAdministrator, false)
            : null;
}
