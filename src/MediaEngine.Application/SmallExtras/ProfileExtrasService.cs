using MediaEngine.Contracts.SmallExtras;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.SmallExtras;

/// <summary>What saving a person's switches did.</summary>
internal sealed record ProfileExtrasSaveResult(ProfileExtrasSettingsDto? Settings, string? Problem, bool NotFound);

/// <summary>
/// A person's theme music and weekly digest switches (spec small-extras D3, D4). Both are off until the person turns them on. A Kids
/// profile's digest can also go to one administrator of its household, and only an administrator chooses who: the Kids profile's own save
/// keeps what a parent chose. The caller has already been checked as the person themselves or an administrator of their household.
/// </summary>
internal sealed class ProfileExtrasService(IProfileExtrasRepository extras, IProfileRepository profiles, TimeProvider clock)
{
    /// <summary>The person's switches, or null when the profile does not exist.</summary>
    public async Task<ProfileExtrasSettingsDto?> GetAsync(Guid profileId, Guid? callerProfileId, CancellationToken ct)
    {
        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        return profile is null ? null : await ReadAsync(profile, callerProfileId, ct).ConfigureAwait(false);
    }

    /// <summary>Saves the switches. A parent choice that is not one of the household's administrators is refused.</summary>
    public async Task<ProfileExtrasSaveResult> SaveAsync(Guid profileId, Guid? callerProfileId, SaveProfileExtrasSettingsRequest request, CancellationToken ct)
    {
        var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return new(null, $"Profile '{profileId}' not found.", NotFound: true);
        }

        var current = await extras.GetAsync(profileId, ct).ConfigureAwait(false);
        var choices = await ParentChoicesAsync(profile, callerProfileId, ct).ConfigureAwait(false);

        // Who else sees a Kids digest is a parent's choice; for anyone else there is no such choice.
        var copyTo = current.DigestCopyToProfileId;
        if (!profile.IsKidsProfile)
        {
            copyTo = null;
        }
        else if (choices.Count > 0)
        {
            if (request.DigestCopyToProfileId is { } wanted && choices.All(choice => choice.Id != wanted))
            {
                return new(null, "That person cannot be sent this digest.", NotFound: false);
            }

            copyTo = request.DigestCopyToProfileId;
        }

        try
        {
            await extras.SaveAsync(profileId, request.ThemeMusicEnabled, request.DigestEnabled, copyTo, clock.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (KeyNotFoundException ex)
        {
            return new(null, ex.Message, NotFound: true);
        }

        return new(await ReadAsync(profile, callerProfileId, ct).ConfigureAwait(false), null, NotFound: false);
    }

    private async Task<ProfileExtrasSettingsDto> ReadAsync(Profile profile, Guid? callerProfileId, CancellationToken ct)
    {
        var settings = await extras.GetAsync(profile.Id, ct).ConfigureAwait(false);
        var choices = await ParentChoicesAsync(profile, callerProfileId, ct).ConfigureAwait(false);
        return new ProfileExtrasSettingsDto
        {
            ThemeMusicEnabled = settings.ThemeMusicEnabled,
            DigestEnabled = settings.DigestEnabled,
            DigestCopyToProfileId = settings.DigestCopyToProfileId,
            IsKidsProfile = profile.IsKidsProfile,
            ParentChoices = [.. choices.Select(choice => new ProfileExtrasParentChoiceDto { ProfileId = choice.Id, DisplayName = choice.DisplayName })],
        };
    }

    /// <summary>
    /// The administrators of a Kids profile's household that its digest may also go to. Empty for anyone else, and empty when the caller is
    /// the Kids profile itself: a parent makes this choice, not the child.
    /// </summary>
    private async Task<IReadOnlyList<Profile>> ParentChoicesAsync(Profile profile, Guid? callerProfileId, CancellationToken ct)
    {
        if (!profile.IsKidsProfile || callerProfileId == profile.Id)
        {
            return [];
        }

        return [.. (await profiles.GetAllAsync(ct).ConfigureAwait(false))
            .Where(other => other.Id != profile.Id
                && !other.IsKidsProfile
                && (other.IsServerAdministrator || other.IsHouseholdAdministrator)
                && other.HouseholdId == profile.HouseholdId)
            .OrderBy(other => other.SortPosition)
            .ThenBy(other => other.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }
}
