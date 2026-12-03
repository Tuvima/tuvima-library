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
        services.AddTuvimaToolsArea();
        // Fetching FFmpeg, Tesseract and ExifTool on request: fixed addresses and checksums from config/tool_downloads.json.
        // Redirects are followed by hand, to an allow-list of hosts, so the client itself must not follow them.
        services.AddTuvimaHttpClient(HttpToolDownloadSource.HttpClientName, TimeSpan.FromMinutes(30), addStandardResilience: false)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        // The two face models (spec view-people-search WP6): fetched once, automatically, checked against pinned checksums, listed in Tools.
        services.AddTuvimaFaceModels();
        services.AddHostedService<MediaEngine.Application.Faces.FaceModelDownloadService>();
        services.AddHostedService<ToolRequirementsStartupService>();
        return services;
    }
}
