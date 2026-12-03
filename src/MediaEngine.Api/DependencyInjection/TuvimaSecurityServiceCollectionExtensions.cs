using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Notifications;
using MediaEngine.Application.Security;
using MediaEngine.Application.Setup;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaSecurityServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaSecurity(this IServiceCollection services)
    {
        services.AddScoped<IUsableAdministratorService, UsableAdministratorService>();
        services.AddScoped<SecureAccountGate>();
        services.AddScoped<RecentSignInGuard>();
        services.AddScoped<HouseholdManagementService>();
        services.AddScoped<HouseholdLibraryAccessService>();
        services.AddScoped<HouseholdKidSettingsService>();
        services.AddScoped<IPersonalScopeAuthorizer, PersonalScopeAuthorizer>();
        services.AddScoped<AccountNoticeService>();
        services.AddScoped<ProfileNoticeService>();
        services.AddScoped<ManagedClientDeviceService>();
        services.AddScoped<ManagedSessionService>();
        services.AddSingleton<ClientAuthorizationService>();
        services.AddScoped<PhoneBackupProfileService>();
        services.AddSingleton<DeviceActionThrottle>();
        services.AddScoped<DeviceProfileSwitchService>();
        services.AddSingleton<IContainerProbe, EnvironmentContainerProbe>();
        return services;
    }
}
