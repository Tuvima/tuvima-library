using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<CompanionAnswer?> LookupCompanionAsync(CompanionQuestion request, CancellationToken ct = default);
    Task<CompanionPreferences?> ReadCompanionPreferencesAsync(CancellationToken ct = default);
    Task<bool> SaveCompanionPreferencesAsync(CompanionPreferenceChange change, CancellationToken ct = default);
    Task<CompanionFunding[]?> ReadCompanionFundingAsync(CancellationToken ct = default);
    Task<bool> SaveCompanionFundingAsync(CompanionFundingChange change, CancellationToken ct = default);
}

public sealed partial class EngineApiClient
{
    public Task<CompanionAnswer?> LookupCompanionAsync(CompanionQuestion request, CancellationToken ct = default) =>
        PostAsync<CompanionQuestion, CompanionAnswer>("POST /api/v1/companion/lookup", "/api/v1/companion/lookup", request, ct: ct);
    public Task<CompanionPreferences?> ReadCompanionPreferencesAsync(CancellationToken ct = default) =>
        GetAsync<CompanionPreferences>("GET /api/v1/me/ai/companion", "/api/v1/me/ai/companion", ct: ct);
    public async Task<bool> SaveCompanionPreferencesAsync(CompanionPreferenceChange change, CancellationToken ct = default) =>
        await PostAsync<CompanionPreferenceChange, bool>("POST /api/v1/me/ai/companion", "/api/v1/me/ai/companion", change, ct: ct) == true;
    public Task<CompanionFunding[]?> ReadCompanionFundingAsync(CancellationToken ct = default) =>
        GetAsync<CompanionFunding[]>("GET /ai/cloud/companion", "/ai/cloud/companion", ct: ct);
    public async Task<bool> SaveCompanionFundingAsync(CompanionFundingChange change, CancellationToken ct = default) =>
        await PostAsync<CompanionFundingChange, bool>("POST /ai/cloud/companion", "/ai/cloud/companion", change, ct: ct) == true;
}
