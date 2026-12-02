using MediaEngine.Api.Services.Tools;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.LocalAssets.Ocr;
using MediaEngine.Application.Tools;
using MediaEngine.Application.Tools.ExifTool;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaToolRequirementsServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaToolRequirements(this IServiceCollection services)
    {
        services.AddSingleton<IToolRuntimeProbe, ToolRuntimeProbe>();
        services.AddSingleton<IToolRequirementsService, ToolRequirementsService>();
        // ExifTool writes the profile name into View files: found in tools/exiftool, TUVIMA_EXIFTOOL_PATH or on the search path,
        // and run once per batch through a single long-lived process.
        services.AddSingleton<IExifToolLocator, ExifToolLocator>();
        services.AddSingleton<IExifToolRunner, ExifToolRunner>();
        services.AddSingleton<ToolLocationService>();
        // Fetching FFmpeg, Tesseract and ExifTool on request: fixed addresses and checksums from config/tool_downloads.json.
        // Redirects are followed by hand, to an allow-list of hosts, so the client itself must not follow them.
        services.AddTuvimaHttpClient(HttpToolDownloadSource.HttpClientName, TimeSpan.FromMinutes(30), addStandardResilience: false)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IToolDownloadSource, HttpToolDownloadSource>();
        // The two face models (spec view-people-search WP6): fetched once, automatically, checked against pinned checksums, listed in Tools.
        services.AddTuvimaFaceModels();
        services.AddHostedService<MediaEngine.Application.Faces.FaceModelDownloadService>();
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
        services.AddHostedService<ToolRequirementsStartupService>();
        return services;
    }
}
