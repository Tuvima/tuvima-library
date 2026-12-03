namespace MediaEngine.Api.Tests;

/// <summary>
/// The source of the settings connection point as one surface. The routes stay in <c>SettingsEndpoints.cs</c> and its partial files; what
/// each one does lives in the services of <c>Application/Settings</c> they call (health pass WP19 file 5). Tests that read source text to pin
/// a route's behaviour read the route together with the service that now holds it.
/// </summary>
internal static class SettingsSurfaceSource
{
    public static readonly string[] EndpointFiles =
    [
        "SettingsEndpoints.cs",
        "SettingsEndpoints.Providers.cs",
        "SettingsEndpoints.Pipelines.cs",
    ];

    public static readonly string[] ServiceFiles =
    [
        "AuthSettingsService.cs",
        "LibrarySettingsReadService.cs",
        "LibrarySettingsWriteService.cs",
        "LibraryConfigurationValidation.cs",
        "WriteBackSettingsService.cs",
        "PathProbeService.cs",
        "ProviderSettingsService.cs",
        "ProviderStatusMapper.cs",
        "ProviderSampleService.cs",
        "ProviderIconService.cs",
        "OrganizationTemplateService.cs",
        "PipelineSettingsService.cs",
        "MediaTypeSettingsService.cs",
        "ServerGeneralSettingsService.cs",
    ];

    public static string Endpoint(string file) => Read("src/MediaEngine.Api/Endpoints/" + file);

    // The settings services moved into the Application module (health pass WP28 part B); only AuthSettingsService, which needs the
    // shell's secure-account gate, is still in the shell's services folder.
    public static string Service(string file) =>
        Read((file == "AuthSettingsService.cs" ? "src/MediaEngine.Api/Services/Settings/" : "src/MediaEngine.Application/Settings/") + file);

    /// <summary>Every route file and every service file the settings routes were split into, as one text.</summary>
    public static string All() =>
        string.Concat(EndpointFiles.Select(Endpoint)) + string.Concat(ServiceFiles.Select(Service));

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", relativePath)));
}
