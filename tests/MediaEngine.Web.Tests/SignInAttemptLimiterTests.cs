using System.Net;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Tests;

public sealed class SignInAttemptLimiterTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static DefaultHttpContext Context(string address)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.Connection.LocalPort = 5016;
        return context;
    }

    private static SignInAttemptLimiter Limiter(ManualClock clock) =>
        new(new IngressClassifier(proxyPort: null, trustedLocalNetworks: null), clock);

    [Theory]
    [InlineData(IngressKind.ThisComputer)]
    [InlineData(IngressKind.HomeNetwork)]
    public void NonRemoteCallerWithoutAnAddress_IsAllowedAndNotCounted(IngressKind kind)
    {
        var limiter = Limiter(new ManualClock());

        for (var index = 0; index < 50; index++)
        {
            Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire((IPAddress?)null, kind, out _));
        }

        Assert.Equal(0, limiter.TrackedKeyCount);
    }

    private sealed class CapturingLogger : ILogger<SignInAttemptLimiter>
    {
        public List<LogLevel> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(logLevel);
    }

    private static DefaultHttpContext ProxyContext(int localPort)
    {
        var context = Context("127.0.0.1");
        context.Connection.LocalPort = localPort;
        return context;
    }

    [Fact]
    public void ProxyPortAndDirectLoopbackVisitors_AreNotRefused()
    {
        var classifier = new IngressClassifier(proxyPort: 5017, trustedLocalNetworks: null, trustedProxies: ["127.0.0.1"]);
        var logger = new CapturingLogger();
        var limiter = new SignInAttemptLimiter(classifier, new ManualClock(), logger);

        // Through the proxy port, forwarded headers give the real visitor address and the proxy is fine.
        var viaProxyPort = Context("203.0.113.9");
        viaProxyPort.Connection.LocalPort = 5017;
        Assert.Null(limiter.PlaceRefusal(viaProxyPort));
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(viaProxyPort, out _));

        // A visitor connecting straight to the main port (no trusted proxy is configured here), such as the owner on this computer.
        Assert.Null(new SignInAttemptLimiter(new IngressClassifier(5017, null), new ManualClock(), logger).PlaceRefusal(ProxyContext(5016)));
        Assert.Empty(logger.Entries);
    }

    [Theory]
    [InlineData("127.0.0.1", 5016, null, true)]
    [InlineData("127.0.0.1", 5017, 5017, false)]
    [InlineData("127.0.0.2", 5016, null, false)]
    [InlineData("::ffff:127.0.0.1", 5016, 5017, true)]
    public void IsProxyOnMainPort_OnlyFlagsAConfiguredProxyOffTheProxyPort(string address, int localPort, int? proxyPort, bool expected)
    {
        var classifier = new IngressClassifier(proxyPort, null, trustedProxies: ["127.0.0.1"]);

        Assert.Equal(expected, classifier.IsProxyOnMainPort(IPAddress.Parse(address), localPort));
        Assert.False(classifier.IsProxyOnMainPort(null, localPort));
    }

    [Fact]
    public void KeyedAttempts_AreLimitedPerKey()
    {
        var limiter = Limiter(new ManualClock());
        for (var index = 0; index < 10; index++)
        {
            Assert.True(limiter.TryAcquireKey("switch-pin:a", 10, out _));
        }

        Assert.False(limiter.TryAcquireKey("switch-pin:a", 10, out _));
        Assert.True(limiter.TryAcquireKey("switch-pin:b", 10, out _));
    }

    [Fact]
    public void OutsideVisitor_IsSlowedAfterFiveTriesInAMinute_AndFreeAgainAfterIt()
    {
        var clock = new ManualClock();
        var limiter = Limiter(clock);
        var visitor = IPAddress.Parse("203.0.113.9");

        for (var attempt = 0; attempt < SignInAttemptLimiter.RemotePerMinute; attempt++)
        {
            Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(visitor, IngressKind.Remote, out _));
        }

        Assert.Equal(SignInAttemptResult.TooManyAttempts, limiter.Acquire(visitor, IngressKind.Remote, out var wait));
        Assert.InRange(wait, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));

        clock.Now += TimeSpan.FromSeconds(61);
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(visitor, IngressKind.Remote, out _));
    }

    [Fact]
    public void OneOutsideVisitorsWrongTries_NeverSlowAnotherVisitor()
    {
        var limiter = Limiter(new ManualClock());
        var guesser = IPAddress.Parse("203.0.113.9");
        for (var attempt = 0; attempt < 20; attempt++)
        {
            limiter.Acquire(guesser, IngressKind.Remote, out _);
        }

        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse("203.0.113.10"), IngressKind.Remote, out _));
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse("192.168.1.20"), IngressKind.HomeNetwork, out _));
    }

    [Fact]
    public void HomeVisitor_GetsTenTriesAMinute_ThenIsSlowed()
    {
        var limiter = Limiter(new ManualClock());
        var phone = IPAddress.Parse("192.168.1.20");

        for (var attempt = 0; attempt < SignInAttemptLimiter.HomePerMinute; attempt++)
        {
            Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(phone, IngressKind.HomeNetwork, out _));
        }

        Assert.Equal(SignInAttemptResult.TooManyAttempts, limiter.Acquire(phone, IngressKind.HomeNetwork, out _));
    }

    [Fact]
    public void OutsideIpv6Visitor_ShareOneAllowanceAcrossItsWholeSixtyFourPrefix()
    {
        var limiter = Limiter(new ManualClock());
        for (var attempt = 0; attempt < SignInAttemptLimiter.RemotePerMinute; attempt++)
        {
            Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse($"2001:db8:1:2::{attempt + 1}"), IngressKind.Remote, out _));
        }

        Assert.Equal(SignInAttemptResult.TooManyAttempts, limiter.Acquire(IPAddress.Parse("2001:db8:1:2:aaaa:bbbb:cccc:dddd"), IngressKind.Remote, out _));
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse("2001:db8:1:3::1"), IngressKind.Remote, out _));
    }

    [Fact]
    public void HomeIpv6Visitor_ShareOneAllowanceAcrossItsWholeSixtyFourPrefix()
    {
        var limiter = Limiter(new ManualClock());
        for (var attempt = 0; attempt < SignInAttemptLimiter.HomePerMinute; attempt++)
        {
            Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse($"fd00:1:2:3::{attempt + 1}"), IngressKind.HomeNetwork, out _));
        }

        // One device rotating through its addresses takes one slot in the table, and one allowance, not one per address.
        Assert.Equal(1, limiter.TrackedKeyCount);
        Assert.Equal(SignInAttemptResult.TooManyAttempts, limiter.Acquire(IPAddress.Parse("fd00:1:2:3:aaaa:bbbb:cccc:dddd"), IngressKind.HomeNetwork, out _));
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse("fd00:1:2:4::1"), IngressKind.HomeNetwork, out _));
    }

    [Fact]
    public void OneDeviceRotatingIpv6Addresses_CannotFillTheTable()
    {
        var limiter = Limiter(new ManualClock());
        for (var rotation = 0; rotation < SignInAttemptLimiter.MaxTrackedKeys * 2; rotation++)
        {
            limiter.Acquire(IPAddress.Parse($"fd00:1:2:3:{rotation:x}::1"), IngressKind.HomeNetwork, out _);
        }

        Assert.Equal(1, limiter.TrackedKeyCount);
    }

    [Fact]
    public void AFullTable_MakesRoomForANewAddress_ByForgettingTheOnesQuietLongest_InsteadOfRefusingEveryone()
    {
        var clock = new ManualClock();
        var limiter = Limiter(clock);
        var oldest = IPAddress.Parse("192.168.1.1");
        var newest = IPAddress.Parse("192.168.1.2");
        for (var attempt = 0; attempt < SignInAttemptLimiter.HomePerMinute; attempt++)
        {
            limiter.Acquire(oldest, IngressKind.HomeNetwork, out _);
        }

        for (var visitor = 0; visitor < SignInAttemptLimiter.MaxTrackedKeys - 2; visitor++)
        {
            clock.Now += TimeSpan.FromMilliseconds(1);
            limiter.Acquire(IPAddress.Parse($"10.{visitor / 65536}.{visitor / 256 % 256}.{visitor % 256}"), IngressKind.HomeNetwork, out _);
        }

        clock.Now += TimeSpan.FromMilliseconds(1);
        for (var attempt = 0; attempt < SignInAttemptLimiter.HomePerMinute; attempt++)
        {
            limiter.Acquire(newest, IngressKind.HomeNetwork, out _);
        }

        Assert.Equal(SignInAttemptLimiter.MaxTrackedKeys, limiter.TrackedKeyCount);

        clock.Now += TimeSpan.FromMilliseconds(1);
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse("172.16.0.9"), IngressKind.HomeNetwork, out _));

        Assert.True(limiter.TrackedKeyCount <= SignInAttemptLimiter.MaxTrackedKeys);
        // The address quiet longest was forgotten; the one that has just been trying is still slowed.
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(oldest, IngressKind.HomeNetwork, out _));
        Assert.Equal(SignInAttemptResult.TooManyAttempts, limiter.Acquire(newest, IngressKind.HomeNetwork, out _));
    }

    [Fact]
    public void AFullTable_NeverForgetsTheAllOutsideVisitorsTotal()
    {
        var clock = new ManualClock();
        var limiter = Limiter(clock);
        for (var visitor = 0; visitor < SignInAttemptLimiter.RemoteTotalPerMinute; visitor++)
        {
            clock.Now += TimeSpan.FromMilliseconds(1);
            Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse($"203.0.113.{visitor + 1}"), IngressKind.Remote, out _));
        }

        for (var visitor = 0; visitor < SignInAttemptLimiter.MaxTrackedKeys; visitor++)
        {
            clock.Now += TimeSpan.FromMilliseconds(1);
            limiter.Acquire(IPAddress.Parse($"10.{visitor / 65536}.{visitor / 256 % 256}.{visitor % 256}"), IngressKind.HomeNetwork, out _);
        }

        clock.Now += TimeSpan.FromMilliseconds(1);
        Assert.Equal(SignInAttemptResult.TooManyAttempts, limiter.Acquire(IPAddress.Parse("198.51.100.7"), IngressKind.Remote, out _));
    }

    [Fact]
    public void AllOutsideVisitorsTogether_AreCappedBelowTheEnginesOwnLimit()
    {
        var limiter = Limiter(new ManualClock());
        for (var visitor = 0; visitor < SignInAttemptLimiter.RemoteTotalPerMinute; visitor++)
        {
            Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse($"198.51.{visitor / 200}.{visitor % 200 + 1}"), IngressKind.Remote, out _));
        }

        Assert.Equal(SignInAttemptResult.TooManyAttempts, limiter.Acquire(IPAddress.Parse("203.0.113.77"), IngressKind.Remote, out _));
        // The home network keeps its own share while strangers use up theirs.
        Assert.Equal(SignInAttemptResult.Allowed, limiter.Acquire(IPAddress.Parse("192.168.1.20"), IngressKind.HomeNetwork, out _));
    }

    [Fact]
    public void OutsideVisitorWithNoAddress_IsRefusedNotCounted()
    {
        var limiter = Limiter(new ManualClock());

        Assert.Equal(SignInAttemptResult.AddressUnknown, limiter.Acquire((IPAddress?)null, IngressKind.Remote, out _));
        Assert.Equal(0, limiter.TrackedKeyCount);
    }

    [Fact]
    public void RequestFromAReverseProxyOnTheMainPort_IsRefusedWithoutCounting()
    {
        var classifier = new IngressClassifier(proxyPort: 5017, trustedLocalNetworks: null, trustedProxies: ["127.0.0.1"]);
        var logger = new CapturingLogger();
        var limiter = new SignInAttemptLimiter(classifier, new ManualClock(), logger);
        var context = ProxyContext(5016);

        Assert.Equal(SignInAttemptLimiter.UseProxyPortMessage, limiter.PlaceRefusal(context));
        Assert.Equal(SignInAttemptResult.UseProxyPort, limiter.Acquire(context, out _));
        Assert.Equal(0, limiter.TrackedKeyCount);
        Assert.Single(logger.Entries);
    }

    [Fact]
    public void FullHttpContext_FromOutside_IsCountedPerConnectionAddress()
    {
        var limiter = Limiter(new ManualClock());
        var outside = Context("203.0.113.9");

        for (var attempt = 0; attempt < SignInAttemptLimiter.RemotePerMinute; attempt++)
        {
            Assert.True(limiter.TryAcquire(outside, out _));
        }

        Assert.False(limiter.TryAcquire(outside, out var wait));
        Assert.True(wait > TimeSpan.Zero);
        Assert.True(limiter.TryAcquire(Context("203.0.113.10"), out _));
    }

    [Fact]
    public void TheTableOfRememberedAddresses_NeverGrowsPastItsCap()
    {
        var limiter = Limiter(new ManualClock());
        for (var visitor = 0; visitor < SignInAttemptLimiter.MaxTrackedKeys + 50; visitor++)
        {
            limiter.Acquire(IPAddress.Parse($"10.{visitor / 65536}.{visitor / 256 % 256}.{visitor % 256}"), IngressKind.HomeNetwork, out _);
        }

        Assert.True(limiter.TrackedKeyCount <= SignInAttemptLimiter.MaxTrackedKeys);
    }

}
