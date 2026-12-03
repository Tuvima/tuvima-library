namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>Controls the conversion that is running right now, for the actions that stop one film's copy.</summary>
public interface IMobileVersionJobControl
{
    /// <summary>
    /// Stops the copy being made for this version, if one is running, and clears its pieces; the version ends "removed on purpose".
    /// True when a running copy was stopped.
    /// </summary>
    bool CancelRunning(Guid assetId, string label);
}
