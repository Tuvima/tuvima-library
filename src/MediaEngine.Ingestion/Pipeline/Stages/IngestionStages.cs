
namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The seven steps a file goes through, in the order they run.</summary>
public sealed record IngestionStages(
    SettleDetectStage Settle,
    HashDedupeStage HashDedupe,
    ProcessStage Process,
    ScoreIdentifyStage ScoreIdentify,
    OrganizeStage Organize,
    WriteBackStage WriteBack,
    IdentityJobStage IdentityJob);
