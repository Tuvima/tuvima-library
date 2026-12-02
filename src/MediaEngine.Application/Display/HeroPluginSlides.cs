using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Plugins;

namespace MediaEngine.Application.Display;

/// <summary>One item a plugin suggested for the Home hero, ready to be matched against the items the Home hero may show.</summary>
public sealed record HeroPluginNomination(Guid ItemId, string PluginId, string PluginName, string Reason, int Strength, bool FromLocalAi);

/// <summary>
/// Where the Home hero learns what plugins suggested (Home page redesign spec WP8, Plugin architecture C21). A suggestion only names an
/// item and a reason; the Library checks it and draws it with its own components. The hero never waits on a plugin: this reads what is
/// already stored.
/// </summary>
public interface IHeroPluginSlides
{
    /// <summary>The suggestions this person may see: from plugins that are on, not switched off by this profile, and allowed for the item.</summary>
    Task<IReadOnlyList<HeroPluginNomination>> NominationsAsync(Guid? profileId, PluginAudience? requester, CancellationToken ct);

    /// <summary>Every plugin that can suggest slides, with this profile's switch for each, for the Home settings page.</summary>
    Task<IReadOnlyList<(string PluginId, string Name, bool Enabled)>> PluginsAsync(Guid profileId, CancellationToken ct);
}
