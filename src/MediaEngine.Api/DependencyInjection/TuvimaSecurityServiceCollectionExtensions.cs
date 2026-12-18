using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Notifications;
using MediaEngine.Application.ProviderStatus;
using MediaEngine.Application.Security;
using MediaEngine.Application.Setup;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;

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
        services.AddScoped<ManagedTuvimaIdLinkService>();
        services.AddSingleton<ClientAuthorizationService>();
        services.AddScoped<PhoneBackupProfileService>();
        services.AddScoped<PhoneBackupChoiceService>();
        services.AddSingleton<DeviceActionThrottle>();
        services.AddScoped<DeviceProfileSwitchService>();
        services.AddSingleton<IContainerProbe, EnvironmentContainerProbe>();
        return services;
    }

    /// <summary>
    /// Who is asking and what they may do: the permission registry, the request authority resolver, sign-in, the authorization
    /// policies and their handlers, and the Dashboard's service credential. Called from <c>Program.cs</c> straight after
    /// <c>AddTuvimaStorage()</c>, at the position these registrations always had.
    /// </summary>
    public static IServiceCollection AddTuvimaApiSecurity(this IServiceCollection services, string configDirectory)
    {
        services.AddSingleton<IPermissionRegistry, PermissionRegistry>();
        services.AddScoped<IRequestAuthorityResolver, RequestAuthorityResolver>();
        services.AddScoped<TuvimaIdMemberRule>();
        services.AddScoped<DashboardAuthorityProjector>();
        services.AddScoped<IAccountAccessMutationService, AccountAccessMutationService>();
        services.AddScoped<ApplicationAdministrationService>();
        services.AddScoped<IntegrationHealthService>();
        services.AddScoped<IGrantAdminUnlockService, GrantAdminUnlockService>();
        services.AddSingleton<LibraryVisibilityRule>();
        services.AddScoped<IAccountAccessDecisionService, AccountAccessDecisionService>();
        services.AddScoped<ISelfServiceAuthorizationService>(sp => (AccountAccessDecisionService)sp.GetRequiredService<IAccountAccessDecisionService>());
        services.AddScoped<MediaEngine.Domain.Contracts.IAuthorizationEvaluator, MediaEngine.Api.Security.AuthorizationEvaluator>();
        services.AddScoped<CatalogueResourceAuthorizationService>();
        services.AddSingleton<IAuthorizationAuditWriter, AuthorizationAuditWriter>();
        services.AddSingleton(new DashboardServiceCredentialOptions(configDirectory));
        services.AddSingleton<DashboardServiceCredentialRecognizer>();
        services.AddSingleton<DashboardServiceCredentialBootstrapper>();
        services.AddSingleton<IntercomTokenService>();
        services.AddSingleton<MediaEngine.Identity.Contracts.ITwoStepSecretProtector, DataProtectionTwoStepSecretProtector>();
        services.AddSingleton<IntercomConnectionLimiter>();
        services.AddAuthentication(TuvimaAuthDefaults.Scheme)
            .AddScheme<AuthenticationSchemeOptions, TuvimaAuthenticationHandler>(TuvimaAuthDefaults.Scheme, _ => { });
        services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthPolicies.Authenticated, policy => policy.RequireAuthenticatedUser());
            options.AddPolicy(AuthPolicies.Administrator, policy =>
                policy.RequireAuthenticatedUser().AddRequirements(new EffectiveAdministratorRequirement(true)));
            options.AddPolicy(AuthPolicies.AdministratorEligibility, policy =>
                policy.RequireAuthenticatedUser().AddRequirements(new EffectiveAdministratorRequirement(false)));
            options.AddPolicy(AuthPolicies.HumanSelfService, policy =>
                policy.RequireAuthenticatedUser().AddRequirements(new HumanSelfServiceRequirement()));
            options.AddPolicy(AuthPolicies.DashboardService, policy =>
                policy.RequireClaim(TuvimaClaimTypes.DashboardService, "true"));
            options.AddPolicy(AuthPolicies.DashboardInteractive, policy =>
                policy.RequireClaim(TuvimaClaimTypes.DashboardService, "true")
                    .RequireClaim(TuvimaClaimTypes.ActiveProfileId));
            options.AddPolicy(AuthPolicies.IntercomConnect, policy =>
                policy.RequireClaim(TuvimaClaimTypes.DashboardService, "true"));
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });
        services.AddScoped<IAuthorizationHandler, EffectiveAdministratorHandler>();
        services.AddScoped<IAuthorizationHandler, HumanSelfServiceHandler>();
        services.AddScoped<IAuthorizationHandler, ApplicationPermissionHandler>();
        services.AddScoped<IAuthorizationHandler, AdministratorOrApplicationHandler>();
        services.AddScoped<IAuthorizationHandler, HumanOrApplicationPermissionHandler>();
        return services;
    }
}
