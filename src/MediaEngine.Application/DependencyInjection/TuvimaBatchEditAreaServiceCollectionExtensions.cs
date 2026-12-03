using MediaEngine.Application.BatchEdit;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaBatchEditAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaBatchEditArea(this IServiceCollection services)
    {
        services.AddSingleton<ILibraryBatchEditService, LibraryBatchEditService>();
        return services;
    }
}
