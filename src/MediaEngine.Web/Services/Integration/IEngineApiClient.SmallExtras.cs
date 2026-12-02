using MediaEngine.Contracts.SmallExtras;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /api/v1/household-messages - the messages the active profile has not closed. Null when the Engine cannot be reached.</summary>
    Task<HouseholdMessageListResponse?> GetHouseholdMessagesAsync(CancellationToken ct = default) => Task.FromResult<HouseholdMessageListResponse?>(null);

    /// <summary>POST /api/v1/household-messages/{id}/dismiss - closes one message for the active profile.</summary>
    Task<bool> DismissHouseholdMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);

    /// <summary>POST /notifications/household-message - an administrator's message. Problem is the Engine's plain sentence when it refused it.</summary>
    Task<(bool Sent, string? Problem)> SendHouseholdMessageAsync(SendHouseholdMessageRequest request, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((false, null));

    /// <summary>GET /profiles/{id}/settings/extras - a person's theme music and weekly digest switches.</summary>
    Task<ProfileExtrasSettingsDto?> GetProfileExtrasSettingsAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult<ProfileExtrasSettingsDto?>(null);

    /// <summary>PUT /profiles/{id}/settings/extras - saves a person's switches; null when it could not be saved.</summary>
    Task<ProfileExtrasSettingsDto?> SaveProfileExtrasSettingsAsync(Guid profileId, SaveProfileExtrasSettingsRequest request, CancellationToken ct = default) => Task.FromResult<ProfileExtrasSettingsDto?>(null);

    /// <summary>GET /api/v1/theme-music/{titleId} - whether the active profile has theme music on and the title has a tune.</summary>
    Task<ThemeMusicDto?> GetThemeMusicAsync(string titleId, CancellationToken ct = default) => Task.FromResult<ThemeMusicDto?>(null);

    /// <summary>GET /api/v1/weekly-digests - the weekly digests the active profile may show on Home.</summary>
    Task<WeeklyDigestListResponse?> GetWeeklyDigestsAsync(CancellationToken ct = default) => Task.FromResult<WeeklyDigestListResponse?>(null);

    /// <summary>POST /api/v1/weekly-digests/{id}/dismiss - closes one digest card for the active profile.</summary>
    Task<bool> DismissWeeklyDigestAsync(Guid digestId, CancellationToken ct = default) => Task.FromResult(false);
}
