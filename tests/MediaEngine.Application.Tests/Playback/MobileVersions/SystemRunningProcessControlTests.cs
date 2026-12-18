using System.Diagnostics;
using MediaEngine.Application.Playback.MobileVersions;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>
/// The real look at, and ending of, one process by id (a leftover video tool after an Engine kill). Each test starts a harmless long-running
/// program of its own; the Windows paths are in the local checks.
/// </summary>
public sealed class SystemRunningProcessControlTests
{
    private readonly SystemRunningProcessControl _control = new(NullLogger<SystemRunningProcessControl>.Instance);

    private static Process StartSleeper()
    {
        var process = Process.Start(new ProcessStartInfo("sleep", "30") { UseShellExecute = false, CreateNoWindow = true })!;
        return process;
    }

    [Fact]
    public void ARunningProcess_IsFound_WithItsProgramAndStartTime()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var sleeper = StartSleeper();
        try
        {
            var facts = _control.Find(sleeper.Id);

            Assert.NotNull(facts);
            Assert.EndsWith("sleep", facts.ExecutablePath, StringComparison.Ordinal);
            Assert.InRange((facts.StartedAt - new DateTimeOffset(sleeper.StartTime.ToUniversalTime())).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        }
        finally
        {
            sleeper.Kill();
        }
    }

    [Fact]
    public void AVerifiedProcess_IsEnded()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // Check immediately after launch, including while the loader is still mapping modules.
        for (var attempt = 0; attempt < 12; attempt++)
        {
            using var sleeper = StartSleeper();
            try
            {
                var facts = _control.Find(sleeper.Id);
                Assert.NotNull(facts);
                Assert.EndsWith("sleep", facts.ExecutablePath, StringComparison.Ordinal);
                Assert.True(_control.Stop(sleeper.Id, facts));
                Assert.True(sleeper.WaitForExit(TimeSpan.FromSeconds(10)));
                Assert.NotEqual(0, sleeper.ExitCode);
            }
            finally
            {
                if (!sleeper.HasExited)
                {
                    sleeper.Kill();
                }
            }
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/different/sleep")]
    public void AProcessWithAnUnknownOrDifferentExecutable_IsLeftRunning(string? path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var sleeper = StartSleeper();
        try
        {
            var facts = _control.Find(sleeper.Id);
            Assert.NotNull(facts);
            Assert.True(_control.Stop(sleeper.Id, facts with { ExecutablePath = path }));
            Assert.False(sleeper.HasExited);
        }
        finally
        {
            sleeper.Kill();
        }
    }

    [Fact]
    public void AProcessThatIsNotTheOneThatWasVerified_IsLeftRunning()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var sleeper = StartSleeper();
        try
        {
            var facts = _control.Find(sleeper.Id)!;
            var someoneElse = facts with { StartedAt = facts.StartedAt.AddHours(1) };

            Assert.True(_control.Stop(sleeper.Id, someoneElse));
            Assert.False(sleeper.HasExited);
        }
        finally
        {
            sleeper.Kill();
        }
    }

    [Fact]
    public void AProcessThatIsNotRunning_IsNotFound_AndStoppingItReportsItGone()
    {
        using var finished = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd" : "true", OperatingSystem.IsWindows() ? "/c exit" : string.Empty) { UseShellExecute = false, CreateNoWindow = true })!;
        finished.WaitForExit();
        var id = finished.Id;

        Assert.Null(_control.Find(id));
        Assert.True(_control.Stop(id, new RunningProcessFacts(DateTimeOffset.UtcNow, "x")));
    }
}
