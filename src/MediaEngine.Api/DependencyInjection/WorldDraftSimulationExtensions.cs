#if DEBUG
using MediaEngine.Application.Enrichment.WorldDrafts;

namespace MediaEngine.Api.DependencyInjection;

internal static class WorldDraftSimulationExtensions
{
    public static void AddWorldDraftSimulation(this WebApplicationBuilder builder, string configDirectory)
    {
        if (builder.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("TUVIMA_WORLD_DRAFT_SIMULATION") == "1")
        {
            builder.Services.AddSingleton<IWorldDraftSimulation>(
                WorldDraftSimulation.Load(Path.Combine(configDirectory, "world-draft.simulated.json")));
        }
    }
}
#endif
