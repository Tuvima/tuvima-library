using MediaEngine.Api.DependencyInjection;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Jobs;

namespace MediaEngine.Api.Tests;

public sealed class ProviderResourceBudgetTests
{
    private sealed class Clock : TimeProvider
    {
        internal long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }

    [Fact]
    public void DifferentIdsShareTheWindowAndAttemptsDoNotExtendTheDeadline()
    {
        var clock = new Clock();
        var config = new ProviderConfiguration
        {
            Name = "fixture",
            Endpoints = new() { ["api"] = "https://example.test/api" },
            RateLimit = new() { RequestsPerResourcePerHour = 2 }
        };
        var budget = Assert.IsType<ProviderResourceBudget>(ProviderResourceBudget.Create(config, clock));
        void Issue(int id) => budget.Reserve(new Uri($"https://example.test/api/issue/{id}/?page={id}"));
        Issue(1);
        clock.Ticks += TimeSpan.FromMinutes(20).Ticks;
        Issue(2);
        budget.Reserve(new Uri("https://example.test/api/volume/1/"));
        Assert.Equal(TimeSpan.FromMinutes(40), Assert.Throws<RateLimitedDependencyException>(() => Issue(3)).RetryAfter);
        clock.Ticks += TimeSpan.FromMinutes(40).Ticks;
        Issue(3);
        Assert.Equal(TimeSpan.FromMinutes(20), Assert.Throws<RateLimitedDependencyException>(() => Issue(4)).RetryAfter);
    }
}
