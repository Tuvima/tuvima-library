using MediaEngine.Contracts.Startup;
using MediaEngine.Web.Components;
using MediaEngine.Web.Endpoints;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Startup;
using Microsoft.Extensions.Hosting.WindowsServices;

using var processInstanceLease = ProcessInstanceLease.TryAcquire(ProcessInstanceLease.DashboardLeaseName);
if (!processInstanceLease.IsAcquired)
{
    Console.WriteLine("Library Dashboard is already running; the duplicate launch will exit without replacing it.");
    return;
}

var builder = WebApplication.CreateBuilder(args);
// Started from a build folder without the Development setting, the style and script files of the app and its
// shared libraries are not found and the browser gets a page instead of a file (a white screen). Load them
// the same way Development does; a published copy has them beside the app and needs nothing.
if (!builder.Environment.IsDevelopment())
{
    builder.WebHost.UseStaticWebAssets();
}
builder.Services.AddHttpContextAccessor();
SettingsNav.ConfigureEnvironment(builder.Environment.IsProduction());

// ── Windows Service hosting ────────────────────────────────────────────────────
// Integrates with the Windows Service Control Manager when the Dashboard is
// installed as a Windows service via the .exe installer.  No-op on Linux / Docker.
builder.Host.UseWindowsService(options => options.ServiceName = "Tuvima Library Dashboard");
if (!WindowsServiceHelpers.IsWindowsService())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
    builder.Logging.AddConsole();
    builder.Logging.AddDebug();
}

builder.Logging.ProtectRequestQueries();

// The cast grant is a secret that sits in the URL path, and the HTTP client factory prints every request address.
builder.Logging.AddFilter(MediaEngine.Web.Endpoints.CastReceiverRelayEndpoints.ProxyLogCategory, LogLevel.None);
// One list of supported cultures (languages plus regional spellings such as en-GB) for the pipeline and the language cookie route.
var supportedCultures = MediaEngine.Web.Services.Localization.AppCultures.Supported.ToList();

// Each call below registers one part of the Dashboard; the modules live in Startup/.
var network = builder.AddDashboardNetworking();
builder.Services.AddDashboardUi(supportedCultures, network.Config);
var registeredExternalProviders = builder.Services.AddDashboardAuthentication(network.Config);
builder.Services.AddDashboardEngineClients(builder.Configuration, network.ConfigDirectory, network.Config);
builder.Services.AddDashboardState(network.Config);

var app = builder.Build();

app.UseDashboardPipeline(network.ProxyPort, network.Settings);
app.MapDashboardEndpoints(supportedCultures, registeredExternalProviders);

app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

try
{
    app.Run();
}
catch (IOException ex) when (StartupFailureClassifier.IsAddressAlreadyInUse(ex))
{
    app.Logger.LogError(ex, "Library Dashboard could not start because one of its configured addresses is already in use");
    Console.Error.WriteLine("Library Dashboard could not start because port 5016 is already in use. Stop the process using that port, then start Library again.");
    Environment.ExitCode = 98;
}
