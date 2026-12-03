namespace MediaEngine.Domain.Models;

/// <summary>
/// What identifies a video-tool process the Engine started in the background: its process id, the moment the operating system says it
/// started and the program file it runs. A process id alone can be handed to another program after a restart; the three together
/// tell the same process from a stranger.
/// </summary>
/// <param name="ProcessId">The operating system's process id.</param>
/// <param name="StartedAt">When the process started (UTC), as the operating system reports it.</param>
/// <param name="ExecutablePath">The program file the process runs.</param>
public sealed record BackgroundProcessStart(int ProcessId, DateTimeOffset StartedAt, string ExecutablePath);
