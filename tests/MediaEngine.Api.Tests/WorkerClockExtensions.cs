namespace MediaEngine.Api.Tests;

internal static class WorkerClockExtensions
{
    public static async Task<SteppingTimer> ExpectTimerAsync(
        this SteppingClock clock,
        Microsoft.Extensions.Hosting.BackgroundService worker,
        TimeSpan expected)
    {
        var timer = Assert.IsType<SteppingTimer>(await clock.NextTimerAsync(worker.ExecuteTask!));
        Assert.Equal(expected, timer.DueTime);
        return timer;
    }
}
