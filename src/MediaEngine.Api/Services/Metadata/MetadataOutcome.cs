namespace MediaEngine.Api.Services.Metadata;

/// <summary>How a metadata action ended when it did not simply succeed. The connection point turns it into the same problem answer it gave before.</summary>
internal enum MetadataOutcomeKind
{
    Ok,
    BadRequest,
    NotFound,
}

/// <summary>A refusal with its plain reason; converts to the outcome of whatever the action would otherwise have returned.</summary>
internal readonly record struct MetadataFailure(MetadataOutcomeKind Kind, string Detail);

/// <summary>Builds the refusals a metadata service can return.</summary>
internal static class MetadataOutcome
{
    public static MetadataFailure BadRequest(string detail) => new(MetadataOutcomeKind.BadRequest, detail);

    public static MetadataFailure NotFound(string detail) => new(MetadataOutcomeKind.NotFound, detail);
}

/// <summary>
/// What a metadata service answers: the value, or a refusal with its reason. Services return this instead of an HTTP result so
/// the connection point only shapes the answer.
/// </summary>
internal readonly record struct MetadataOutcome<T>(MetadataOutcomeKind Kind, T? Value, string? Detail)
{
    public static implicit operator MetadataOutcome<T>(T value) => new(MetadataOutcomeKind.Ok, value, null);

    public static implicit operator MetadataOutcome<T>(MetadataFailure failure) => new(failure.Kind, default, failure.Detail);
}
