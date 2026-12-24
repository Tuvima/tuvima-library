using MediaEngine.Contracts.Details;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<WorldDraftView?> WorldDraftAsync(Guid title, WorldDraftCommand command);
    Task<PrivateWorld?> ListWorldsAsync();
    Task<PrivateWorld?> ReadWorldAsync(Guid title);
    Task<PrivateWorld?> SaveWorldAsync(Guid title, CrewEdit edit);
}

public sealed partial class EngineApiClient
{
    public Task<WorldDraftView?> WorldDraftAsync(Guid title, WorldDraftCommand command) =>
        PostAsync<WorldDraftCommand, WorldDraftView>("POST /api/v1/me/worlds/{title}/draft", $"/api/v1/me/worlds/{title:D}/draft", command);

    public Task<PrivateWorld?> ListWorldsAsync() =>
        GetAsync<PrivateWorld>("GET /api/v1/me/worlds/", "/api/v1/me/worlds/", logAsWarning: false);

    public Task<PrivateWorld?> ReadWorldAsync(Guid title) =>
        GetAsync<PrivateWorld>("GET /api/v1/me/worlds/{title}", $"/api/v1/me/worlds/{title:D}", logAsWarning: false);

    public Task<PrivateWorld?> SaveWorldAsync(Guid title, CrewEdit edit) =>
        PostAsync<CrewEdit, PrivateWorld>("POST /api/v1/me/worlds/{title}", $"/api/v1/me/worlds/{title:D}", edit);
}
