using MediaEngine.Domain.Models;

namespace MediaEngine.Domain.Contracts;

/// <summary>
/// Resolves the correct actor for a character at a given timeline year,
/// using temporal qualifiers on performer relationship edges.
/// </summary>
public interface IEraActorResolverService
{
    /// <summary>
    /// Resolve performers for all supplied characters with batched relationship and
    /// person reads. Characters without a performer are omitted from the result.
    /// </summary>
    Task<IReadOnlyDictionary<string, ActorResolution>> ResolveActorsForEraAsync(
        IEnumerable<string> characterQids,
        int? timelineYear = null,
        CancellationToken ct = default);
}
