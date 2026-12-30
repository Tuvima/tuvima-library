using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Progress;

public sealed record ReaderPush(
    [property: JsonPropertyName("document")] string? Document,
    [property: JsonPropertyName("progress")] string? Progress,
    [property: JsonPropertyName("percentage")] double? Percentage);

public sealed record ReaderAuthorization(string Authorized);
public sealed record ReaderDocument(string Document);
public sealed record ReaderReceipt(string Document, long Timestamp);
public sealed record ReaderPosition(string Document, string? Progress = null, double? Percentage = null,
    long? Timestamp = null, string? Device = null, [property: JsonPropertyName("device_id")] string? DeviceId = null);
