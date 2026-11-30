namespace MediaEngine.Providers;

// Universe graph payloads remain frozen in their existing owner until the
// dedicated Universe/Chronicle contract packet is authorized.

public sealed record FictionalEntityEnrichedEvent(
    Guid EntityId,
    string Label,
    string EntitySubType,
    string? UniverseQid);

