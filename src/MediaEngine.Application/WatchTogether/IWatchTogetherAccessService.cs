using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.WatchTogether;

/// <summary>The answer to "may this person take part": a yes, or a refusal code from <see cref="WatchTogetherRefusals"/> with plain words.</summary>
public sealed record WatchTogetherAccessDecision(bool Allowed, string Reason = "", string Message = "")
{
    public static readonly WatchTogetherAccessDecision Yes = new(true);

    public static WatchTogetherAccessDecision No(string reason, string message) => new(false, reason, message);
}

/// <summary>Whether one signed-in person may watch one file. The real one asks the catalogue's own access rule, the same one streams use.</summary>
public interface IWatchTogetherTitleAccess
{
    /// <summary>True only for a film or episode (never the Vault) that this authority may play.</summary>
    ValueTask<bool> CanWatchAsync(RequestAuthority authority, Guid assetId, CancellationToken ct = default);
}

/// <summary>Who has the Library open or an app connected right now (spec D6: invite people who are online or have the app).</summary>
public interface IWatchTogetherPresence
{
    ValueTask<IReadOnlySet<Guid>> OnlineProfileIdsAsync(CancellationToken ct = default);
}

/// <summary>
/// Who may take part in Watch Together (spec D2, D7, D10; WP2). Every check starts from the person's own authority and the Engine's normal
/// access rules; nothing here widens what a profile may watch.
/// </summary>
public interface IWatchTogetherAccessService
{
    /// <summary>
    /// May this signed-in person start or join a session about <paramref name="assetId"/>? Requires a signed-in person with a profile, access to the title, and for a
    /// Kid's profile a parent's yes. A request clearly from outside the home also needs away access on and a person with a password, a passkey or a Tuvima ID.
    /// </summary>
    ValueTask<WatchTogetherAccessDecision> EvaluateMemberAsync(
        RequestAuthority authority, Guid assetId, bool requestIsOutside, CancellationToken ct = default);

    /// <summary>May this profile be invited to a session about <paramref name="assetId"/>? The same rules as <see cref="EvaluateMemberAsync"/> read for that profile, plus their own "allow invites" setting.</summary>
    ValueTask<WatchTogetherAccessDecision> EvaluateInviteeAsync(Guid profileId, Guid assetId, CancellationToken ct = default);

    /// <summary>Everyone the caller could invite to watch <paramref name="assetId"/>.</summary>
    ValueTask<WatchTogetherInviteeListDto> ListInviteesAsync(Guid assetId, Guid requestingProfileId, CancellationToken ct = default);

    /// <summary>The members who may not watch <paramref name="assetId"/> (used when the title changes), so they can be taken out of the room.</summary>
    ValueTask<IReadOnlyList<Guid>> MembersWithoutAccessAsync(IReadOnlyList<WatchTogetherPerson> members, Guid assetId, CancellationToken ct = default);
}
