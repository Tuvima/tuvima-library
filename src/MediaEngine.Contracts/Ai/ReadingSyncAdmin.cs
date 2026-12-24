namespace MediaEngine.Contracts.Ai;

public sealed record ReadingSyncChange(string Action);

/// <summary>Server totals only. A sample is a short check, never a percentage of the book.</summary>
public sealed record ReadingSyncStatus(
    bool SpeechEnabled, bool AudioPackEnabled, bool Paused, bool MaintenanceOnly,
    string MaintenanceWindow, string State, int Files, int Unprepared, int Total,
    int Checked, int Matched, int Deferred, bool Running)
{
    public bool PredictionEnabled { get; init; }
}
