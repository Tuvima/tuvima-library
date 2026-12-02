using MediaEngine.Api.Security;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.ReadServices;

internal static class ActiveProfileResolver
{
    // The profile always comes from the device token, never from a request value.
    internal static async Task<Profile?> ResolveActiveProfileAsync(
        HttpContext http,
        IProfileRepository profiles,
        CancellationToken ct)
    {
        var authority = await http.RequestServices
            .GetRequiredService<IRequestAuthorityResolver>()
            .ResolveAsync(http, ct);
        return authority.ActiveProfileId is { } profileId
            ? await profiles.GetByIdAsync(profileId, ct)
            : null;
    }
}
