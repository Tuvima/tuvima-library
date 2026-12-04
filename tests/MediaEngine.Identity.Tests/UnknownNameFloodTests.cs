using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Entities;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Identity.Tests;

/// <summary>
/// Wrong tries for sign-in names nobody has are remembered in a table of limited size. A flood of made-up names must not switch the pause off
/// for a name being guessed, and the table must stay bounded.
/// </summary>
public sealed class UnknownNameFloodTests : IDisposable
{
    private const int TableSize = 10;

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_unknown_names_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
    private readonly FirstPartyIdentityService _service;

    public UnknownNameFloodTests()
    {
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _service = new FirstPartyIdentityService(
            new IdentityRepository(_database), new AccountRepository(_database), new ProfileRepository(_database),
            new PasswordHasher<AccountCredential>(), new PasswordHasher<ProfileCredential>(),
            _clock, new FixedPolicy())
        {
            MaxTrackedUnknownNames = TableSize,
        };
    }

    [Fact]
    public async Task AFullTable_StillPausesANewUnknownName_AfterTheSameWrongTriesAsAnyOther()
    {
        for (var name = 0; name < TableSize; name++)
        {
            await WrongTryAsync($"flood-{name}");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        var answers = new List<bool>();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            answers.Add((await WrongTryAsync("fresh-target")).LockedOut);
        }

        Assert.Equal([false, false, false, false, true], answers);
        Assert.True((await WrongTryAsync("fresh-target")).LockedOut);
    }

    [Fact]
    public async Task AFullTable_ForgetsTheNamesTriedLongestAgoFirst_AndKeepsTheRecentOnes()
    {
        var count = 0;
        // An old name has four wrong tries, then a newer one has four, then enough others to fill the table.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await WrongTryAsync("old-name");
        }

        _clock.Advance(TimeSpan.FromMinutes(1));
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await WrongTryAsync("recent-name");
        }

        _clock.Advance(TimeSpan.FromMinutes(1));
        for (; count < TableSize - 2; count++)
        {
            await WrongTryAsync($"filler-{count}");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        // One more name than the table holds: the oldest (old-name) is forgotten to make room.
        await WrongTryAsync("one-too-many");
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True((await WrongTryAsync("recent-name")).LockedOut);
        Assert.False((await WrongTryAsync("old-name")).LockedOut);
    }

    private Task<AuthenticationAttemptResult> WrongTryAsync(string name) =>
        _service.AuthenticatePasswordAsync(name, "not the password at all", "device", "Phone", "Dashboard", ingress: ClientIngress.Remote);

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class FixedPolicy : IAuthenticationPolicyProvider
    {
        public AuthSettings GetCurrent() => new();
    }
}
