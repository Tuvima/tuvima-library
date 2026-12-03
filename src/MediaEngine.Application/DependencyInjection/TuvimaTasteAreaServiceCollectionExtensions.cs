using MediaEngine.Application.Taste;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaTasteAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaTasteArea(this IServiceCollection services)
    {
        services.AddScoped<PersonalTasteService>();
        return services;
    }
}
