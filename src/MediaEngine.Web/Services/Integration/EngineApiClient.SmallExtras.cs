using System.Net.Http.Json;
using MediaEngine.Contracts.SmallExtras;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<HouseholdMessageListResponse?> GetHouseholdMessagesAsync(CancellationToken ct = default) =>
        GetAsync<HouseholdMessageListResponse>("GET /api/v1/household-messages", "/api/v1/household-messages", ct: ct);

    public Task<bool> DismissHouseholdMessageAsync(Guid messageId, CancellationToken ct = default) =>
        PostAsync("POST /api/v1/household-messages/{id}/dismiss", $"/api/v1/household-messages/{messageId:D}/dismiss", new { }, ct: ct);

    public async Task<(bool Sent, string? Problem)> SendHouseholdMessageAsync(SendHouseholdMessageRequest request, CancellationToken ct = default)
    {
        const string endpoint = "POST /notifications/household-message";
        try
        {
            using var response = await _http.PostAsJsonAsync("/notifications/household-message", request, ct);
            if (response.IsSuccessStatusCode)
            {
                ClearFailure(endpoint);
                return (true, null);
            }

            // A message the Engine refuses comes back as one plain sentence; it is shown as it is.
            var sentence = await ReadProblemDetailAsync(response, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.BadRequest && !string.IsNullOrWhiteSpace(sentence))
            {
                return (false, sentence);
            }

            await RecordHttpFailureAsync(endpoint, response, ct);
            return (false, null);
        }
        catch (OperationCanceledException) { return (false, null); }
        catch (Exception ex)
        {
            RecordExceptionFailure(endpoint, ex);
            return (false, null);
        }
    }

    public Task<ProfileExtrasSettingsDto?> GetProfileExtrasSettingsAsync(Guid profileId, CancellationToken ct = default) =>
        GetAsync<ProfileExtrasSettingsDto>("GET /profiles/{id}/settings/extras", $"/profiles/{profileId:D}/settings/extras", ct: ct);

    public Task<ProfileExtrasSettingsDto?> SaveProfileExtrasSettingsAsync(Guid profileId, SaveProfileExtrasSettingsRequest request, CancellationToken ct = default) =>
        PutAsync<SaveProfileExtrasSettingsRequest, ProfileExtrasSettingsDto>(
            "PUT /profiles/{id}/settings/extras", $"/profiles/{profileId:D}/settings/extras", request, ct: ct);

    public Task<ThemeMusicDto?> GetThemeMusicAsync(string titleId, CancellationToken ct = default) =>
        Guid.TryParse(titleId, out var id)
            ? GetAsync<ThemeMusicDto>("GET /api/v1/theme-music/{titleId}", $"/api/v1/theme-music/{id:D}", logAsWarning: false, ct: ct)
            : Task.FromResult<ThemeMusicDto?>(null);

    public Task<WeeklyDigestListResponse?> GetWeeklyDigestsAsync(CancellationToken ct = default) =>
        GetAsync<WeeklyDigestListResponse>("GET /api/v1/weekly-digests", "/api/v1/weekly-digests", ct: ct);

    public Task<bool> DismissWeeklyDigestAsync(Guid digestId, CancellationToken ct = default) =>
        PostAsync("POST /api/v1/weekly-digests/{id}/dismiss", $"/api/v1/weekly-digests/{digestId:D}/dismiss", new { }, ct: ct);
}
