using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Networking;

/// <summary>
/// When to look at the certificate next (away connection spec C1): daily with a little random spread so many servers do not call Tuvima at
/// once, then 1 hour, 6 hours and 24 hours after failures. The certificate itself is only ordered when about a third of its life is left
/// (<see cref="MediaEngine.Domain.Services.ServerCertificates.ServerCertificateStatus.RenewalDue"/>), so a daily look usually does nothing.
/// </summary>
public static class CertificateRenewalSchedule
{
    public static readonly TimeSpan Daily = TimeSpan.FromHours(24);
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromHours(1), TimeSpan.FromHours(6), TimeSpan.FromHours(24)];

    /// <param name="failuresInARow">0 after a good look, otherwise how many looks in a row failed.</param>
    /// <param name="serviceRetryAfter">What Tuvima asked for ("try again in"), if anything; it is never shorter than a minute.</param>
    /// <param name="jitter">A value from 0 to 1 that spreads daily looks over an extra two hours.</param>
    public static TimeSpan Next(int failuresInARow, TimeSpan? serviceRetryAfter, double jitter)
    {
        if (serviceRetryAfter is { } asked)
        {
            return asked < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : asked;
        }

        return failuresInARow <= 0
            ? Daily + TimeSpan.FromHours(2 * Math.Clamp(jitter, 0, 1))
            : Backoff[Math.Min(failuresInARow, Backoff.Length) - 1];
    }
}

/// <summary>Keeps the secure connection's certificate fresh in the background. It does nothing unless the owner turned the door on.</summary>
public sealed class CertificateRenewalHostedService(
    RouterDoorService door,
    TimeProvider time,
    ILogger<CertificateRenewalHostedService> logger) : BackgroundService
{
    private int _failures;

    /// <summary>One look at the certificate. Returns how long to wait before the next one.</summary>
    public async Task<TimeSpan> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            var outcome = await door.RenewCertificateAsync(ct).ConfigureAwait(false);
            if (outcome is null || outcome.Failure is null)
            {
                _failures = 0;
                return CertificateRenewalSchedule.Next(0, outcome?.RetryAfter, Random.Shared.NextDouble());
            }

            _failures++;
            logger.LogWarning("The secure connection's certificate could not be renewed ({Reason}).", outcome.Failure);
            return CertificateRenewalSchedule.Next(_failures, outcome.RetryAfter, 0);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException)
        {
            _failures++;
            logger.LogWarning("The certificate renewal look failed ({Reason}).", ex.GetType().Name);
            return CertificateRenewalSchedule.Next(_failures, null, 0);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A short wait after start-up so the Engine is settled, then the daily rhythm.
        var wait = TimeSpan.FromMinutes(2);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(wait, time, stoppingToken).ConfigureAwait(false);
                wait = await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
