using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Linking this server to Tuvima ID (spec tuvima-id-sign-in, ID-WP1; contract 3.1, 3.2 and 3.4). Everything is started by an administrator's action;
/// nothing is sent while the server is unlinked and nobody is linking. Status never calls Tuvima.
/// </summary>
public interface ITuvimaIdLinkService
{
    Task<TuvimaIdStatusResponse> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Makes the installation id and key if they do not exist yet, asks Tuvima ID for a code, and returns it for the owner to approve.</summary>
    Task<TuvimaIdStartLinkResponse> StartLinkAsync(string? serverName, CancellationToken ct = default);

    /// <summary>One check of whether the owner approved the code. Asked sooner than Tuvima ID's interval, it answers "pending" without bothering Tuvima ID.</summary>
    Task<TuvimaIdLinkPollResponse> PollLinkAsync(CancellationToken ct = default);

    /// <summary>Tells Tuvima ID to let go of this server, then removes the link and key here. Nothing changes here when Tuvima ID cannot be reached. Also clears a link Tuvima ID already let go of.</summary>
    Task<TuvimaIdUnlinkResponse> UnlinkAsync(CancellationToken ct = default);

    /// <summary>Makes a new key, saves it as pending, has Tuvima ID accept it (signed with the old one), and makes it current only when Tuvima ID answers 204.</summary>
    Task<TuvimaIdKeyRotationOutcome> RotateKeyAsync(CancellationToken ct = default);

    /// <summary>Marks the link "Unlinked from Tuvima ID", as when Tuvima ID's token endpoint answers <c>invalid_client</c>. The key is kept until the owner unlinks here or links again.</summary>
    Task TreatAsUnlinkedAsync(CancellationToken ct = default);
}
