using MediaEngine.Application.Libraries;
using MediaEngine.Application.Libraries.Moves;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaLibrariesAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaLibrariesArea(this IServiceCollection services)
    {
        services.AddSingleton<LibraryItemDeletionService>();
        services.AddSingleton(sp => new RecycleBinService(
            sp.GetRequiredService<AssetPathService>().DataRoot,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("MediaEngine.Application.Libraries.RecycleBinService")));
        services.AddSingleton<ExcludedFileService>();
        services.AddSingleton<IEntityRescorer, ClaimRescorer>();
        // Removes the files Tuvima wrote for a title that a library move or a change of kind merged away. Registered here only, so every composition has it.
        services.AddSingleton<MoveOwnedFileCleaner>();
        services.AddSingleton<FolderJobService>();
        services.AddSingleton<FolderKindChangeRunner>();
        services.AddSingleton<FolderKindChangeService>();
        services.AddSingleton<LibraryAddFilesService>();
        return services;
    }

    public static IServiceCollection AddTuvimaLibraryMovesArea(this IServiceCollection services)
    {
        services.AddSingleton<IMoveListProvider, AlbumTrackMoveListProvider>();
        services.AddSingleton<IMoveListProvider, SeasonEpisodeMoveListProvider>();
        services.AddSingleton<IMoveListProvider, SeriesAddAnywayOnlyMoveListProvider>();
        services.AddSingleton<IMoveListProvider, AudiobookPartMoveListProvider>();
        services.AddSingleton<MoveListRegistry>();
        services.AddSingleton<MoveFilePlanner>();
        services.AddSingleton<ILibraryMoveService, LibraryMoveService>();
        return services;
    }
}
