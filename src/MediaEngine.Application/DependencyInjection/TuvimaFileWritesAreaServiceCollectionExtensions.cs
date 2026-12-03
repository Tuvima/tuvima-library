using MediaEngine.Application.FileWrites;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaFileWritesAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaFileWritesArea(this IServiceCollection services)
    {
        services.AddSingleton<MediaEngine.Domain.Contracts.IFileWriteQueue, FileWriteQueue>();
        services.AddSingleton<RestoredFileWriteQueuer>();
        return services;
    }
}
