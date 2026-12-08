using MediaEngine.Domain.Entities;

namespace MediaEngine.Application.Services;

/// <summary>
/// Which Tuvima ID a profile sits under. A Tuvima ID stands for a whole household and is kept on the account of the person who linked it
/// (<see cref="AccountExternalLogin.LinkedProfileId"/>), but every profile of that household reaches Library through it (self-hosted apps contract 4.5,
/// spec sign-in-without-email D3). So a profile is under a Tuvima ID when its own account holds one, or any other account of its household does.
/// Reads the data store only; nothing is sent to Tuvima.
/// </summary>
public interface ITuvimaIdHouseholdLogin
{
    /// <summary>The Tuvima ID login (for the configured Tuvima ID address) the profile sits under, or null when there is none or the feature is off. Its subject is the private id: never hand it to a client.</summary>
    Task<AccountExternalLogin?> FindForProfileAsync(Guid profileId, CancellationToken ct = default);
}
