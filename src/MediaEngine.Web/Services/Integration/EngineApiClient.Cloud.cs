using MediaEngine.Contracts.Ai;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<CloudOverview?> CloudSettingsAsync(bool personal, CancellationToken ct = default);
    Task<CloudResult?> ChangeCloudSettingsAsync(bool personal, CloudCommand command, CancellationToken ct = default);
}

public sealed partial class EngineApiClient
{
    public Task<CloudOverview?> CloudSettingsAsync(bool personal, CancellationToken ct = default) =>
        personal ? GetAsync<CloudOverview>("GET /api/v1/me/ai", "/api/v1/me/ai", ct: ct)
            : GetAsync<CloudOverview>("GET /ai/cloud", "/ai/cloud", ct: ct);
    public Task<CloudResult?> ChangeCloudSettingsAsync(bool personal, CloudCommand command, CancellationToken ct = default) =>
        personal ? PostAsync<CloudCommand, CloudResult>("POST /api/v1/me/ai", "/api/v1/me/ai", command, ct: ct)
            : PostAsync<CloudCommand, CloudResult>("POST /ai/cloud", "/ai/cloud", command, ct: ct);
}
