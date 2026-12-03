using MediaEngine.Application.Vault;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaVaultAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaVaultArea(this IServiceCollection services)
    {
        services.AddSingleton<VaultImageService>();
        services.AddSingleton<VaultAdministrationService>();
        services.AddSingleton<VaultOperationGate>();
        services.AddSingleton<VaultFolderAttachmentService>();
        services.AddSingleton<VaultMoveSignal>();
        services.AddSingleton<VaultMoveService>();
        services.AddSingleton<VaultMoveRunner>();
        return services;
    }
}
