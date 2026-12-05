namespace MediaEngine.Domain.Contracts;

/// <summary>
/// Told after a profile's name was saved with a new value (spec tuvima-id-sign-in amendment A3: the name Tuvima ID shows for a person on this
/// server follows the name of the profile that linked the household's Tuvima ID). A listener never fails the rename: it does its own work
/// best-effort and logs what it cannot do.
/// </summary>
public interface IProfileNameChangeListener
{
    Task ProfileNameChangedAsync(Guid profileId, CancellationToken ct = default);
}
