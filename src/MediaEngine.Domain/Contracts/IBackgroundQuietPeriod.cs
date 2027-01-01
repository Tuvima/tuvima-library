namespace MediaEngine.Domain.Contracts;

/// <summary>True after setup when no interactive request is running or has recently completed.</summary>
public interface IBackgroundQuietPeriod
{
    bool IsQuiet { get; }
}
