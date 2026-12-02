using MediaEngine.Api.Services.Plugins;
using MediaEngine.Application.Display;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Plugins;

namespace MediaEngine.Api.Services.Display;

public sealed class HeroPluginSlides(
    PluginDisplayService display,
    PluginCatalog catalog,
    IPluginAccessGate gate,
    IProfileHeroSettingsRepository settings) : IHeroPluginSlides
{
    public const int MaximumNominations = 20;

    // Read more than the hero can use, because suggestions for items this person cannot see or that are not ready are skipped afterwards.
    private const int ReadAtMost = 100;

    public async Task<IReadOnlyList<HeroPluginNomination>> NominationsAsync(Guid? profileId, PluginAudience? requester, CancellationToken ct)
    {
        var offered = await display.ListSlotAsync(PluginDisplaySlot.HomeHeroCandidate, ReadAtMost, ct).ConfigureAwait(false);
        if (offered.Count == 0)
        {
            return [];
        }

        var switchedOff = profileId is { } profile
            ? await settings.GetSwitchedOffPluginsAsync(profile, ct).ConfigureAwait(false)
            : new HashSet<string>();
        var result = new List<HeroPluginNomination>(offered.Count);
        foreach (var item in offered)
        {
            if (switchedOff.Contains(item.PluginId) || !Guid.TryParse(item.SubjectId, out var itemId))
            {
                continue;
            }

            var access = await gate.CheckAsync(new PluginAccessQuery(item.PluginId, requester, null, itemId), ct).ConfigureAwait(false);
            if (access != PluginAccessOutcome.Allowed)
            {
                continue;
            }

            result.Add(new HeroPluginNomination(itemId, item.PluginId, item.PluginName, item.Text, item.Strength, item.FromLocalAi));
            if (result.Count >= MaximumNominations)
            {
                break;
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<(string PluginId, string Name, bool Enabled)>> PluginsAsync(Guid profileId, CancellationToken ct)
    {
        var switchedOff = await settings.GetSwitchedOffPluginsAsync(profileId, ct).ConfigureAwait(false);
        return catalog.List()
            .Where(plugin => plugin.Enabled && plugin.LoadError is null
                && plugin.Manifest.Permissions.Contains(PluginPermissionIds.DisplaySlots, StringComparer.Ordinal))
            .OrderBy(plugin => plugin.Manifest.Name, StringComparer.OrdinalIgnoreCase)
            .Select(plugin => (plugin.Manifest.Id, plugin.Manifest.Name, !switchedOff.Contains(plugin.Manifest.Id)))
            .ToList();
    }
}
