using MediaEngine.Application.Review;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaReviewAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaReviewArea(this IServiceCollection services)
    {
        services.AddSingleton<IReviewMoveToTvService, ReviewMoveToTvService>();
        services.AddScoped<IReviewChooseService, ReviewChooseService>();
        return services;
    }
}
