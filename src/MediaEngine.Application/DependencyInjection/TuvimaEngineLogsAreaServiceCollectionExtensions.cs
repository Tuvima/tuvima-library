using MediaEngine.Application.EngineLogs;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaEngineLogsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaEngineLogsArea(this IServiceCollection services)
    {
        services.AddSingleton(EngineLogLocation.FromEnvironment());
        services.AddSingleton<ITechnicalLogService, TechnicalLogService>();
        services.AddSingleton<ILogExportService, LogExportService>();
        return services;
    }
}
