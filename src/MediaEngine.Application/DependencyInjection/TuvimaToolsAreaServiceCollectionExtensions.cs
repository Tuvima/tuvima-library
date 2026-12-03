using MediaEngine.Application.LocalAssets.Ocr;
using MediaEngine.Application.Tools;
using MediaEngine.Application.Tools.ExifTool;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaToolsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaToolsArea(this IServiceCollection services)
    {
        services.AddSingleton<IToolRuntimeProbe, ToolRuntimeProbe>();
        services.AddSingleton<IToolRequirementsService, ToolRequirementsService>();
        // ExifTool writes the profile name into View files: found in tools/exiftool, TUVIMA_EXIFTOOL_PATH or on the search path,
        // and run once per batch through a single long-lived process.
        services.AddSingleton<IExifToolLocator, ExifToolLocator>();
        services.AddSingleton<IExifToolRunner, ExifToolRunner>();
        services.AddSingleton<ToolLocationService>();
        services.AddSingleton<IToolDownloadSource, HttpToolDownloadSource>();
        services.AddSingleton<IToolProcessLauncher, ShellProcessLauncher>();
        services.AddSingleton(ToolInstallPlatform.Current);
        services.AddSingleton<IToolInstallerService>(provider => new ToolInstallerService(
            provider.GetRequiredService<IConfigurationLoader>(),
            provider.GetRequiredService<TuvimaDataPaths>(),
            provider.GetRequiredService<IOcrService>(),
            provider.GetRequiredService<IToolDownloadSource>(),
            provider.GetRequiredService<IToolProcessLauncher>(),
            provider.GetRequiredService<ISystemActivityRepository>(),
            provider.GetRequiredService<IHostApplicationLifetime>(),
            provider.GetRequiredService<ToolInstallPlatform>(),
            () => provider.GetRequiredService<IToolRequirementsService>(),
            provider.GetRequiredService<ILogger<ToolInstallerService>>(),
            provider.GetRequiredService<IExifToolLocator>()));
        // Starts the download of a missing Required tool (FFmpeg) at first-run setup and at Engine start-up.
        services.AddSingleton<IToolAutoInstaller, ToolAutoInstaller>();
        // Nothing is held back until the work that holds files registers its own counter in place of this one.
        services.TryAddSingleton<IToolWaitingWorkCounter, NoToolWaitingWorkCounter>();
        return services;
    }
}
