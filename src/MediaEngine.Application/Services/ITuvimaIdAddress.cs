namespace MediaEngine.Application.Services;

/// <summary>Where Tuvima ID is, and which app a sign-in code is for, as the settings hold them. Only an address, never a secret.</summary>
public interface ITuvimaIdAddress
{
    /// <summary>The Tuvima ID address and Library's client id, or null while Tuvima ID is not set up.</summary>
    (string Address, string ClientId)? Current { get; }
}
