using MediaEngine.Api.Services.FileWrites;
using MediaEngine.Api.Services.Plugins;
using MediaEngine.Api.Services.Webhooks;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins every retry timing list the Engine keeps today (health pass WP17: written before the lists moved onto one retry policy, and
/// unchanged by the move): a failed file move, a failed webhook delivery and a failed plugin delivery.
/// </summary>
public sealed class RetryTimingPinTests
{
    [Theory]
    [InlineData(0, null)]
    [InlineData(1, 60)]
    [InlineData(2, 300)]
    [InlineData(3, 1800)]
    [InlineData(4, 7200)]
    [InlineData(5, null)]
    [InlineData(40, null)]
    public void AFailedFileMove_WaitsAMinute_FiveMinutes_HalfAnHour_TwoHours_AndThenIsGivenUp(int attempt, int? seconds)
    {
        var expected = seconds is { } value ? TimeSpan.FromSeconds(value) : (TimeSpan?)null;

        Assert.Equal(expected, FileWriteBackoff.After(attempt));
    }

    [Fact]
    public void TheLongestWaitOfAFailedFileMove_IsTwoHours()
    {
        Assert.Equal(TimeSpan.FromHours(2), FileWriteBackoff.Longest);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(1, 30)]
    [InlineData(2, 120)]
    [InlineData(3, 600)]
    [InlineData(4, 1800)]
    [InlineData(5, 7200)]
    [InlineData(6, 7200)]
    [InlineData(40, 7200)]
    public void AFailedWebhookDelivery_WaitsHalfAMinute_TwoMinutes_TenMinutes_HalfAnHour_ThenTwoHours(int attempt, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), ApplicationWebhookDispatcher.RetryDelay(attempt));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(1, 60)]
    [InlineData(2, 300)]
    [InlineData(3, 1800)]
    [InlineData(4, 7200)]
    [InlineData(5, 43200)]
    [InlineData(6, 43200)]
    [InlineData(40, 43200)]
    public void AFailedPluginDelivery_WaitsAMinute_FiveMinutes_HalfAnHour_TwoHours_ThenTwelveHours(int attempts, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), PluginOutboxWorker.PauseAfter(attempts));
    }

    [Fact]
    public void ThePluginOutbox_LooksEveryHalfMinute_AsksForThirtySeconds_AndGivesUpAfterAWeekOrTwelveTries()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), PluginOutboxWorker.CheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), PluginOutboxWorker.DeliveryTimeout);
        Assert.Equal(TimeSpan.FromDays(7), PluginOutboxWorker.GiveUpAfter);
        Assert.Equal(12, PluginOutboxWorker.GiveUpAfterAttempts);
    }
}
