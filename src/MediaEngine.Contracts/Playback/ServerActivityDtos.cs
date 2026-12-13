namespace MediaEngine.Contracts.Playback;

/// <summary>Local calendar days. Viewer time is confirmed forward motion, never elapsed session time.</summary>
public sealed record DeliveryDayDto(DateOnly Date, int Starts, double ViewerSeconds, int Peak);

public sealed record DeliverySessionDto
{
    public Guid ProfileId { get; init; }
    public string Profile { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Device { get; init; }
    public string? Client { get; init; }
    public string? Library { get; init; }
    public string Kind { get; init; } = "";
    public string MediaType { get; init; } = "";
    public string Connection { get; init; } = "";
    public string Outcome { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset LastSeen { get; init; }
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public bool StartedInRange { get; init; }
    public double ViewerSeconds { get; init; }
    public string Method { get; init; } = "";
    public IReadOnlyList<string> Methods { get; init; } = [];
}

public sealed record DeliveryReportDto
{
    public int KeepDays { get; init; }
    public string TimeZone { get; init; } = "";
    public DateTimeOffset AsOf { get; init; }
    public bool Truncated { get; init; }
    public IReadOnlyList<DeliverySessionDto> Sessions { get; init; } = [];
    public IReadOnlyList<DeliveryDayDto> Days { get; init; } = [];
}

/// <summary>Sampled every five seconds. CPU values are percentages of available processor time.</summary>
public sealed record ServerLoadDto(DateTimeOffset At, double? EngineCpu, long MemoryBytes,
    double? ConversionCpu, int Workers, int Queued, int Occupied, int Slots, double? StreamMbps);
