using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.Extras;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Extras;
using MediaEngine.Application.SmallExtras;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>The small extras (spec small-extras): the services live in the Application project; this adds the two seams that reach the Engine's own lookups.</summary>
public static class TuvimaSmallExtrasServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaSmallExtras(this IServiceCollection services)
    {
        services.AddTuvimaSmallExtrasServices();
        services.AddSingleton<IThemeFolderSource, SupportingFileThemeFolderSource>();
        services.AddScoped<IRecentAdditionsSource, CatalogueRecentAdditionsSource>();
        return services;
    }

    /// <summary>The folders a title keeps its supporting files in, the same lookup the supporting-files browser uses.</summary>
    private sealed class SupportingFileThemeFolderSource(ISupportingFileTitleResolver titles) : IThemeFolderSource
    {
        public Task<IReadOnlyList<string>> ResolveFoldersAsync(Guid titleId, CancellationToken ct) => titles.ResolveItemFoldersAsync(titleId, ct);
    }

    /// <summary>Reads the same list Home's Recently added shows, for one profile, so hidden libraries, Kids levels and the Vault are already applied.</summary>
    private sealed class CatalogueRecentAdditionsSource(RecentCatalogueReadService catalogue) : IRecentAdditionsSource
    {
        public async Task<IReadOnlyList<DateTimeOffset>> LoadNewestAddedAtAsync(Guid profileId, int take, CancellationToken ct) =>
            (await catalogue.LoadAsync("all", profileId, null, take, ct).ConfigureAwait(false)).Select(item => item.AddedAt).ToList();
    }
}
