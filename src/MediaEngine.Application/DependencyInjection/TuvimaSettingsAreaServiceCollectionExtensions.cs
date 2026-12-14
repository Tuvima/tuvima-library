using MediaEngine.Application.Settings;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaSettingsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaSettingsArea(this IServiceCollection services)
    {
        services.AddSingleton<ImportFolderApplier>();
        services.AddScoped<LibrarySettingsReadService>();
        services.AddScoped<LibrarySettingsWriteService>();
        services.AddScoped<WriteBackSettingsService>();
        services.AddScoped<PathProbeService>();
        services.AddScoped<ProviderSettingsService>();
        services.AddScoped<ProviderSampleService>();
        services.AddScoped<ProviderIconService>();
        services.AddScoped<OrganizationTemplateService>();
        services.AddScoped<PipelineSettingsService>();
        services.AddScoped<MediaTypeSettingsService>();
        services.AddScoped<ServerGeneralSettingsService>();
        services.AddSingleton<SetupMediaLocationValidationService>();
        return services;
    }
}
