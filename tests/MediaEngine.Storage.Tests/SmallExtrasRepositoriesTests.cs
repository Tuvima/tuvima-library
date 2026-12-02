using Dapper;
using MediaEngine.Domain.Activity;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Storage.Tests;

public sealed class SmallExtrasRepositoriesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath;
    private readonly DatabaseConnection _database;
    private readonly HouseholdMessageRepository _messages;
    private readonly ProfileExtrasRepository _extras;
    private readonly WeeklyDigestRepository _digests;
    private readonly PersonalActivityRepository _activity;

    public SmallExtrasRepositoriesTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_small_extras_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _messages = new HouseholdMessageRepository(_database);
        _extras = new ProfileExtrasRepository(_database);
        _digests = new WeeklyDigestRepository(_database);
        _activity = new PersonalActivityRepository(_database);
    }

    [Fact]
    public async Task AMessageToEveryone_ReachesEveryProfile_IncludingOneMadeAfterItWasSent()
    {
        var alex = SeedProfile("Alex");
        await _messages.AddAsync("Server restarts at 9", null, alex, Now, TimeSpan.FromDays(30));
        var later = SeedProfile("Kid", "RestrictedProfile");

        Assert.Equal("Server restarts at 9", Assert.Single(await _messages.ListForProfileAsync(alex, Now)).Body);
        Assert.Single(await _messages.ListForProfileAsync(later, Now));
    }

    [Fact]
    public async Task AMessageToChosenProfiles_ReachesOnlyThem()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");
        var cy = SeedProfile("Cy");

        await _messages.AddAsync("Dinner is ready", [alex, bea], alex, Now, TimeSpan.FromDays(30));

        Assert.Single(await _messages.ListForProfileAsync(alex, Now));
        Assert.Single(await _messages.ListForProfileAsync(bea, Now));
        Assert.Empty(await _messages.ListForProfileAsync(cy, Now));
    }

    [Fact]
    public async Task ChoosingAProfileThatDoesNotExist_SavesNothing()
    {
        var alex = SeedProfile("Alex");

        await Assert.ThrowsAsync<ArgumentException>(() => _messages.AddAsync("Hi", [alex, Guid.NewGuid()], alex, Now, TimeSpan.FromDays(30)));

        Assert.Empty(await _messages.ListForProfileAsync(alex, Now));
    }

    [Fact]
    public async Task ChoosingNobody_IsRefused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _messages.AddAsync("Hi", [], null, Now, TimeSpan.FromDays(30)));
    }

    [Fact]
    public async Task ClosingAMessage_HidesItForThatProfileOnly()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");
        var message = await _messages.AddAsync("Hello", null, alex, Now, TimeSpan.FromDays(30));

        Assert.True(await _messages.DismissAsync(message.Id, alex, Now));

        Assert.Empty(await _messages.ListForProfileAsync(alex, Now));
        Assert.Single(await _messages.ListForProfileAsync(bea, Now));
    }

    [Fact]
    public async Task ClosingAMessageThatWasNotSentToYou_ChangesNothing()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");
        var message = await _messages.AddAsync("Private", [alex], alex, Now, TimeSpan.FromDays(30));

        Assert.False(await _messages.DismissAsync(message.Id, bea, Now));
        Assert.False(await _messages.DismissAsync(Guid.NewGuid(), alex, Now));
    }

    [Fact]
    public async Task AMessage_IsGoneOnceItsThirtyDaysAreUp_AndIsDeletedWithItsRows()
    {
        var alex = SeedProfile("Alex");
        var message = await _messages.AddAsync("Old news", [alex], alex, Now, TimeSpan.FromDays(30));
        await _messages.DismissAsync(message.Id, alex, Now);

        Assert.Empty(await _messages.ListForProfileAsync(alex, Now.AddDays(30)));
        Assert.Equal(1, await _messages.DeleteExpiredAsync(Now.AddDays(30)));

        Assert.Equal(0, Count("household_messages") + Count("household_message_recipients") + Count("household_message_dismissals"));
    }

    [Fact]
    public async Task DeletingAProfile_RemovesItsPartOfEveryMessage()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");
        await _messages.AddAsync("Hello", [alex, bea], alex, Now, TimeSpan.FromDays(30));

        using (var connection = _database.CreateConnection())
        {
            connection.Execute("DELETE FROM profiles WHERE id = @bea;", new { bea });
        }

        Assert.Equal(1, Count("household_message_recipients"));
        Assert.Equal(1, Count("household_messages"));
    }

    [Fact]
    public async Task ThemeMusicAndTheDigest_AreOffUntilAPersonTurnsThemOn()
    {
        var alex = SeedProfile("Alex");

        Assert.Equal(ProfileExtrasSettings.Default, await _extras.GetAsync(alex));
        Assert.False(ProfileExtrasSettings.Default.ThemeMusicEnabled);
        Assert.False(ProfileExtrasSettings.Default.DigestEnabled);
    }

    [Fact]
    public async Task TheSwitches_AreKeptPerPerson()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");

        await _extras.SaveAsync(alex, themeMusicEnabled: true, digestEnabled: false, null, Now);

        Assert.True((await _extras.GetAsync(alex)).ThemeMusicEnabled);
        Assert.False((await _extras.GetAsync(bea)).ThemeMusicEnabled);
    }

    [Fact]
    public async Task TheMomentTheDigestWasTurnedOn_IsKeptWhileItStaysOn_AndClearedWhenItGoesOff()
    {
        var alex = SeedProfile("Alex");
        await _extras.SaveAsync(alex, false, true, null, Now);
        await _extras.SaveAsync(alex, true, true, null, Now.AddDays(2));

        Assert.Equal(Now, (await _extras.GetAsync(alex)).DigestEnabledAt);

        await _extras.SaveAsync(alex, true, false, null, Now.AddDays(3));
        Assert.Null((await _extras.GetAsync(alex)).DigestEnabledAt);
        Assert.Empty(await _extras.ListDigestProfilesAsync());
    }

    [Fact]
    public async Task SavingSwitchesForAProfileThatDoesNotExist_Fails()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _extras.SaveAsync(Guid.NewGuid(), true, true, null, Now));
    }

    [Fact]
    public async Task AParentChoice_IsDroppedWhenTheDigestIsOff_AndWhenTheParentIsDeleted()
    {
        var kid = SeedProfile("Kid", "RestrictedProfile");
        var parent = SeedProfile("Parent");
        await _extras.SaveAsync(kid, false, true, parent, Now);
        Assert.Equal(parent, (await _extras.GetAsync(kid)).DigestCopyToProfileId);

        using (var connection = _database.CreateConnection())
        {
            connection.Execute("DELETE FROM profiles WHERE id = @parent;", new { parent });
        }

        Assert.Null((await _extras.GetAsync(kid)).DigestCopyToProfileId);

        await _extras.SaveAsync(kid, false, false, SeedProfile("Other"), Now);
        Assert.Null((await _extras.GetAsync(kid)).DigestCopyToProfileId);
    }

    [Fact]
    public async Task TheDigestActivity_CountsTitlesOnceAndOnlyPlaybackInsideTheWeek()
    {
        var alex = SeedProfile("Alex");
        var week = Now.AddDays(-7);
        await AddPlayback(alex, PersonalActivityKinds.Watch, "Movies", "Tremors", week.AddDays(1), 3600, finished: true);
        await AddPlayback(alex, PersonalActivityKinds.Watch, "Movies", "Tremors", week.AddDays(2), 600, finished: false);
        await AddPlayback(alex, PersonalActivityKinds.Listen, "Music", "Song A", week.AddDays(3), 180, finished: true);
        await AddPlayback(alex, PersonalActivityKinds.Listen, "Music", "Song B", week.AddDays(3), 120, finished: true);
        await AddPlayback(alex, PersonalActivityKinds.Read, "Books", "Dune", week.AddDays(4), 1800, finished: false);
        await AddPlayback(alex, PersonalActivityKinds.Watch, "Movies", "Too early", week.AddDays(-1), 9999, finished: true);
        await AddPlayback(alex, PersonalActivityKinds.Watch, "Movies", "Too late", Now.AddHours(1), 9999, finished: true);

        var activity = await _digests.GetActivityAsync(alex, week, Now);

        Assert.Equal(new WeeklyDigestActivity(1, 4200, 2, 300, 1, 1800, 1), activity);
    }

    [Fact]
    public async Task TheDigestActivity_BelongsToOnePersonOnly()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");
        await AddPlayback(alex, PersonalActivityKinds.Watch, "Movies", "Tremors", Now.AddDays(-3), 3600, finished: true);

        var activity = await _digests.GetActivityAsync(bea, Now.AddDays(-7), Now);

        Assert.Equal(new WeeklyDigestActivity(0, 0, 0, 0, 0, 0, 0), activity);
    }

    [Fact]
    public async Task AWeek_IsStoredOncePerPerson()
    {
        var alex = SeedProfile("Alex");

        Assert.True(await _digests.AddAsync(alex, "2026-11-30", Now, "{}"));
        Assert.False(await _digests.AddAsync(alex, "2026-11-30", Now.AddMinutes(5), "{\"again\":true}"));

        Assert.True(await _digests.ExistsAsync(alex, "2026-11-30"));
        Assert.False(await _digests.ExistsAsync(alex, "2026-12-07"));
        Assert.Equal(1, Count("weekly_digests"));
    }

    [Fact]
    public async Task ADigest_IsShownToItsOwnerAndToTheParentTheyChose_ButNotToAnyoneElse()
    {
        var kid = SeedProfile("Kid", "RestrictedProfile");
        var parent = SeedProfile("Parent");
        var stranger = SeedProfile("Stranger");
        await _extras.SaveAsync(kid, false, true, parent, Now.AddDays(-14));
        await _digests.AddAsync(kid, "2026-11-30", Now, "{}");

        Assert.Single(await _digests.ListForViewerAsync(kid, Now.AddDays(-1)));
        var forParent = Assert.Single(await _digests.ListForViewerAsync(parent, Now.AddDays(-1)));
        Assert.Equal("Kid", forParent.ProfileName);
        Assert.Empty(await _digests.ListForViewerAsync(stranger, Now.AddDays(-1)));
    }

    [Fact]
    public async Task ADigestForAParent_StopsWhenTheKidTurnsTheDigestOff()
    {
        var kid = SeedProfile("Kid", "RestrictedProfile");
        var parent = SeedProfile("Parent");
        await _extras.SaveAsync(kid, false, true, parent, Now.AddDays(-14));
        await _digests.AddAsync(kid, "2026-11-30", Now, "{}");

        await _extras.SaveAsync(kid, false, false, null, Now);

        Assert.Empty(await _digests.ListForViewerAsync(parent, Now.AddDays(-1)));
    }

    [Fact]
    public async Task ADigestOlderThanTheCardWindow_IsNotListed()
    {
        var alex = SeedProfile("Alex");
        await _digests.AddAsync(alex, "2026-11-30", Now.AddDays(-3), "{}");

        Assert.Empty(await _digests.ListForViewerAsync(alex, Now.AddDays(-1)));
    }

    [Fact]
    public async Task ClosingADigest_HidesItForThatViewerOnly_AndRefusesAStranger()
    {
        var kid = SeedProfile("Kid", "RestrictedProfile");
        var parent = SeedProfile("Parent");
        var stranger = SeedProfile("Stranger");
        await _extras.SaveAsync(kid, false, true, parent, Now.AddDays(-14));
        await _digests.AddAsync(kid, "2026-11-30", Now, "{}");
        var id = (await _digests.ListForViewerAsync(parent, Now.AddDays(-1))).Single().Id;

        Assert.False(await _digests.DismissAsync(id, stranger, Now));
        Assert.True(await _digests.DismissAsync(id, parent, Now));

        Assert.Empty(await _digests.ListForViewerAsync(parent, Now.AddDays(-1)));
        Assert.Single(await _digests.ListForViewerAsync(kid, Now.AddDays(-1)));
    }

    [Fact]
    public async Task OldDigests_AreDeleted()
    {
        var alex = SeedProfile("Alex");
        await _digests.AddAsync(alex, "2026-09-28", Now.AddDays(-70), "{}");
        await _digests.AddAsync(alex, "2026-11-30", Now, "{}");

        Assert.Equal(1, await _digests.DeleteGeneratedBeforeAsync(Now.AddDays(-60)));
        Assert.Equal(1, Count("weekly_digests"));
    }

    private Task AddPlayback(Guid profile, string kind, string mediaType, string title, DateTimeOffset at, long seconds, bool finished) =>
        _activity.AddPlaybackAsync(
            profile, kind, isMusic: false, Guid.NewGuid(), at,
            new PersonalActivityDevice("Test", "desktop"),
            new PersonalActivitySnapshot(mediaType, title, null, null, null, null, null, null),
            new PersonalActivityProgress(at.AddSeconds(seconds), seconds, finished ? 100 : 40, finished));

    private int Count(string table)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table};");
    }

    private Guid SeedProfile(string name, string role = "StandardUser")
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles(id, display_name, role, created_at) VALUES (@id, @name, @role, @createdAt);",
            new { id, name, role, createdAt = DateTimeOffset.UtcNow.ToString("O") });
        return id;
    }

    public void Dispose()
    {
        _database.Dispose();
        try { File.Delete(_databasePath); }
        catch (IOException) { }
    }
}
