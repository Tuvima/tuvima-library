using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Keeps the Mobile versions settings in <c>config/mobile-versions.json</c> through the configuration loader (the same way
/// <c>transcoding.json</c> is kept). A missing file means the defaults from the spec; a file that holds values the settings do not accept is
/// reported in the log and the defaults apply until it is fixed.
/// </summary>
public sealed class MobileVersionSettingsService(IConfigurationLoader configuration, ILogger<MobileVersionSettingsService> logger) : IMobileVersionSettingsStore
{
    public const string FileName = "mobile-versions";

    public Task<MobileVersionSettings> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stored = configuration.LoadConfig<MobileVersionSettingsDto>(string.Empty, FileName);
        if (stored is null)
        {
            return Task.FromResult(MobileVersionSettings.Default);
        }

        var settings = MobileVersionSettingsMapper.ToSettings(stored, out var problems);
        if (problems.Count > 0)
        {
            logger.LogWarning(
                "config/mobile-versions.json holds values Mobile versions does not accept, so the defaults apply until it is fixed: {Problems}",
                string.Join(" ", problems));
        }
        return Task.FromResult(settings);
    }

    public Task SaveAsync(MobileVersionSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        var problems = settings.Validate();
        if (problems.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", problems), nameof(settings));
        }

        configuration.SaveConfig(string.Empty, FileName, MobileVersionSettingsMapper.ToDto(settings));
        return Task.CompletedTask;
    }
}
