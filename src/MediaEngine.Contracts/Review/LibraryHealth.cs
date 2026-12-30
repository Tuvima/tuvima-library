namespace MediaEngine.Contracts.Review;

public sealed record HealthEvidence(Guid ClaimId, string Source, string Value);
public sealed record HealthField(Guid EntityId, string Title, string MediaType, string? Edition, string Key,
    string? Current, string? Source, bool Protected, string Revision, HealthEvidence[] Alternatives);
public sealed record HealthChange(Guid EntityId, string Key, Guid ClaimId, string Revision, bool Replace);
public sealed record HealthBatch(HealthChange[] Changes);
public sealed record HealthUndo(Guid RepairId, Guid? EntityId);
public sealed record HealthReceipt(Guid RepairId, Guid EntityId, string Title, string Key, string? Before, string After);
public sealed record HealthReview(HealthField[] Fields, bool More, HealthReceipt[] History, bool Older);
