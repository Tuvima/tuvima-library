using System.Globalization;
using MediaEngine.Web.Services.Branding;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Narration;
using MediaEngine.Web.Services.Theming;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.ResponseCompression;

namespace MediaEngine.Web.Startup;

/// <summary>
/// The Dashboard's screens and presentation: Blazor, languages, the first-party dialog and popover services, compression,
/// the theme, the colour palette and the narrated-copy phrases. Called from <c>Program.cs</c>.
/// </summary>
public static class DashboardUiServiceCollectionExtensions
{
    public static IServiceCollection AddDashboardUi(
        this IServiceCollection collection,
        IList<CultureInfo> supportedCultures,
        DashboardConfigurationReader dashboardConfig)
    {
        // ── Blazor ────────────────────────────────────────────────────────────────────
        collection.AddRazorComponents()
            .AddInteractiveServerComponents();

        // ── Localization ──────────────────────────────────────────────────────────────
        // Supported cultures (languages plus regional spellings such as en-GB) come from AppCultures.
        collection.AddLocalization();
        collection.Configure<RequestLocalizationOptions>(opts =>
        {
            opts.DefaultRequestCulture = new RequestCulture(MediaEngine.Web.Services.Localization.AppCultures.Default);
            opts.SupportedCultures = supportedCultures;
            opts.SupportedUICultures = supportedCultures;
            // Cookie provider first so the Dashboard language selection takes effect.
            opts.RequestCultureProviders.Insert(0, new CookieRequestCultureProvider());
        });

        // ── First-party UI ─────────────────────────────────────────────────────────────────
        collection.AddScoped<AppPopoverService>();
        collection.AddScoped<AppDialogService>();
        collection.AddScoped<IAppDialogService>(services => services.GetRequiredService<AppDialogService>());
        collection.AddScoped<MediaEngine.Web.Components.Settings.LibraryFolderAddService>();
        collection.AddMemoryCache();
        collection.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });

        // ── Theming ───────────────────────────────────────────────────────────────────
        // Singleton: dark-mode-only theme shared across all connections.
        collection.AddSingleton<ThemeService>();

        PaletteProvider.Initialize(dashboardConfig.LoadPalette());
        collection.AddHostedService<DashboardPaletteReloadService>();

        // ── Narration ─────────────────────────────────────────────────────────────────
        // Singleton: config-driven phrase templates for hero subtitles and section headings.
        collection.AddSingleton<IPhraseTemplateService, PhraseTemplateService>();
        collection.AddSingleton<StreamingServiceLogoResolver>();
        return collection;
    }
}
