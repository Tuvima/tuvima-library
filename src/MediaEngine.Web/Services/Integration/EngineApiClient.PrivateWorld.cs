using MediaEngine.Contracts.Details;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<WorldDraftView?> WorldDraftAsync(Guid title, WorldDraftCommand command);
    Task<PrivateWorld?> BrowseWorldsAsync(Guid? title);
    Task<bool> CopyLensAsync(Guid asset, LensCopy copy);
    Task<LensView?> ReadLensAsync(Guid asset, LensRequest request);
    Task<GuideSettings?> GetGuideAsync(Guid collection);
    Task<GuideSettings?> SetGuideAsync(Guid collection, GuideUpdate update);
    Task<PrivateWorld?> TransferWorldAsync(Guid asset, WorldTransfer transfer);
    Task<PrivateWorld?> ListWorldsAsync();
    Task<PrivateWorld?> ReadWorldAsync(Guid title);
    Task<PrivateWorld?> SaveWorldAsync(Guid title, CrewEdit edit);
}

public sealed partial class EngineApiClient
{
    public Task<WorldDraftView?> WorldDraftAsync(Guid title, WorldDraftCommand command) =>
        PostAsync<WorldDraftCommand, WorldDraftView>("POST /api/v1/me/worlds/{title}/draft", $"/api/v1/me/worlds/{title:D}/draft", command);

    public Task<PrivateWorld?> BrowseWorldsAsync(Guid? title) =>
        GetAsync<PrivateWorld>("GET /api/v1/me/lens", title == null ? "/api/v1/me/lens" : $"/api/v1/me/lens?title={title:D}", logAsWarning: false);

    public Task<bool> CopyLensAsync(Guid asset, LensCopy copy) =>
        PostAsync<LensCopy, bool>("POST /api/v1/me/lens/{asset}/copy", $"/api/v1/me/lens/{asset:D}/copy", copy);

    public Task<LensView?> ReadLensAsync(Guid asset, LensRequest request) =>
        PostAsync<LensRequest, LensView>("POST /api/v1/me/lens/{asset}", $"/api/v1/me/lens/{asset:D}", request);

    public Task<GuideSettings?> GetGuideAsync(Guid collection) =>
        GetAsync<GuideSettings>("GET /api/v1/me/guides/{collection}", $"/api/v1/me/guides/{collection:D}", logAsWarning: false);

    public Task<GuideSettings?> SetGuideAsync(Guid collection, GuideUpdate update) =>
        PostAsync<GuideUpdate, GuideSettings>("POST /api/v1/me/guides/{collection}", $"/api/v1/me/guides/{collection:D}", update);

    public Task<PrivateWorld?> TransferWorldAsync(Guid asset, WorldTransfer transfer) =>
        PostAsync<WorldTransfer, PrivateWorld>("POST /api/v1/me/worlds/{asset}/transfer", $"/api/v1/me/worlds/{asset:D}/transfer", transfer);

    public Task<PrivateWorld?> ListWorldsAsync() =>
        GetAsync<PrivateWorld>("GET /api/v1/me/worlds/", "/api/v1/me/worlds/", logAsWarning: false);

    public Task<PrivateWorld?> ReadWorldAsync(Guid title) =>
        GetAsync<PrivateWorld>("GET /api/v1/me/worlds/{title}", $"/api/v1/me/worlds/{title:D}", logAsWarning: false);

    public Task<PrivateWorld?> SaveWorldAsync(Guid title, CrewEdit edit) =>
        PostAsync<CrewEdit, PrivateWorld>("POST /api/v1/me/worlds/{title}", $"/api/v1/me/worlds/{title:D}", edit);
}
