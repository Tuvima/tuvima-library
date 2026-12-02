using System.Text.Json;
using Dapper;
using MediaEngine.Api.Services.Extras;
using MediaEngine.Application.SmallExtras;
using MediaEngine.Contracts.SmallExtras;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The small extras (spec small-extras): household messages, theme music and the weekly digest. Runs the real services against a
/// temp data store, with hand-written spies for the catalogue and the title folders.
/// </summary>
public sealed class SmallExtrasTests : IDisposable
{
    // Monday 2026-12-07, 09:00 on a UTC computer: the digest moment (Monday 08:00) has passed.
    private static readonly DateTimeOffset MondayMorning = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima-small-extras-{Guid.NewGuid():N}.db");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tuvima-theme-{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly SmallExtrasConfigurationProvider _configuration = new(() => null);

    public SmallExtrasTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        Directory.CreateDirectory(_folder);
    }

    // ---- Household messages -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AMessage_WithNoWords_OrTooManyWords_IsRefusedWithAPlainReason()
    {
        var service = Messages(MondayMorning);

        Assert.Equal("Write a message to send.", await service.SendAsync(new SendHouseholdMessageRequest { Body = "   " }, null, default));
        Assert.Contains("at most 280", await service.SendAsync(new SendHouseholdMessageRequest { Body = new string('x', 281) }, null, default));
    }

    [Fact]
    public async Task AMessageToChosenPeopleWithNobodyChosen_IsRefused()
    {
        var service = Messages(MondayMorning);

        var problem = await service.SendAsync(new SendHouseholdMessageRequest { Body = "Hi", Everyone = false }, null, default);

        Assert.Contains("Choose who", problem);
    }

    [Fact]
    public async Task AMessageToChosenPeopleWhoDoNotExist_IsRefusedAndNothingIsSaved()
    {
        var service = Messages(MondayMorning);

        var problem = await service.SendAsync(new SendHouseholdMessageRequest { Body = "Hi", Everyone = false, ProfileIds = [Guid.NewGuid()] }, null, default);

        Assert.NotNull(problem);
        Assert.Equal(0, Count("household_messages"));
    }

    [Fact]
    public async Task AMessageToEveryone_IsSeenByAKidsProfileToo_AndClosingItIsPrivateToThatProfile()
    {
        var admin = SeedProfile("Admin", "Administrator");
        var kid = SeedProfile("Kid", "RestrictedProfile");
        var service = Messages(MondayMorning);

        Assert.Null(await service.SendAsync(new SendHouseholdMessageRequest { Body = "  Server restarts at 9  " }, admin, default));

        var kidSees = Assert.Single((await service.ListAsync(kid, default)).Messages);
        Assert.Equal("Server restarts at 9", kidSees.Body);
        Assert.True(await service.DismissAsync(kidSees.Id, kid, default));
        Assert.Empty((await service.ListAsync(kid, default)).Messages);
        Assert.Single((await service.ListAsync(admin, default)).Messages);
    }

    [Fact]
    public async Task AMessage_IsNotShownAfterTheConfiguredThirtyDays()
    {
        var admin = SeedProfile("Admin", "Administrator");
        await Messages(MondayMorning).SendAsync(new SendHouseholdMessageRequest { Body = "Old" }, admin, default);

        Assert.Single((await Messages(MondayMorning.AddDays(29)).ListAsync(admin, default)).Messages);
        Assert.Empty((await Messages(MondayMorning.AddDays(31)).ListAsync(admin, default)).Messages);
    }

    // ---- Theme music --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ThemeMusic_IsTheThemeFileDirectlyNextToTheTitle_WhateverItsCase()
    {
        File.WriteAllText(Path.Combine(_folder, "Theme.MP3"), "x");
        var service = new ThemeMusicService(new Folders(_folder), _configuration);

        var found = await service.FindThemeFileAsync(Guid.NewGuid(), default);

        Assert.Equal("Theme.MP3", Path.GetFileName(found));
    }

    [Fact]
    public async Task ThemeMusic_IsNotLookedForInSubfoldersOrUnderOtherNames()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Extras"));
        File.WriteAllText(Path.Combine(_folder, "Extras", "theme.mp3"), "x");
        File.WriteAllText(Path.Combine(_folder, "soundtrack.mp3"), "x");
        File.WriteAllText(Path.Combine(_folder, "theme.txt"), "x");
        var service = new ThemeMusicService(new Folders(_folder), _configuration);

        Assert.Null(await service.FindThemeFileAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task ThemeMusic_PrefersTheFirstConfiguredNameThenTheFirstExtension()
    {
        File.WriteAllText(Path.Combine(_folder, "theme-music.mp3"), "x");
        File.WriteAllText(Path.Combine(_folder, "theme.ogg"), "x");
        File.WriteAllText(Path.Combine(_folder, "theme.flac"), "x");
        var service = new ThemeMusicService(new Folders(_folder), _configuration);

        Assert.Equal("theme.flac", Path.GetFileName(await service.FindThemeFileAsync(Guid.NewGuid(), default)));
    }

    [Fact]
    public async Task ATitleWithNoFolders_OrAFolderThatIsGone_HasNoThemeMusic()
    {
        Assert.Null(await new ThemeMusicService(new Folders(), _configuration).FindThemeFileAsync(Guid.NewGuid(), default));
        Assert.Null(await new ThemeMusicService(new Folders(Path.Combine(_folder, "missing")), _configuration).FindThemeFileAsync(Guid.NewGuid(), default));
    }

    // ---- Settings file ------------------------------------------------------------------------------------------------------

    [Fact]
    public void WithoutAFile_TheBuiltInValuesApply()
    {
        var settings = _configuration.Current;

        Assert.Equal(30, settings.HouseholdMessage.RetentionDays);
        Assert.Equal("monday", settings.WeeklyDigest.Day);
        Assert.Contains("theme", settings.ThemeMusic.FileNames);
    }

    [Fact]
    public void AnEditedFile_IsReadAgainWithoutARestart_AndAnUnusableOneIsIgnored()
    {
        var provider = new SmallExtrasConfigurationProvider(() => _folder);
        var path = Path.Combine(_folder, "small-extras.json");

        File.WriteAllText(path, "{ \"household_message\": { \"retention_days\": 7, \"max_length\": 100 } }");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal(7, provider.Current.HouseholdMessage.RetentionDays);

        File.WriteAllText(path, "{ \"weekly_digest\": { \"day\": \"someday\" } }");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        Assert.Equal("monday", provider.Current.WeeklyDigest.Day);

        File.WriteAllText(path, "not json");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(30, provider.Current.HouseholdMessage.RetentionDays);
    }

    // ---- Weekly digest ------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheDigestWeek_IsTheSevenDaysBeforeTheMostRecentMondayMorning()
    {
        var after = Digests(MondayMorning, new RecentSpy()).CurrentWeek();
        var before = Digests(MondayMorning.AddHours(-2), new RecentSpy()).CurrentWeek();
        var midWeek = Digests(MondayMorning.AddDays(3), new RecentSpy()).CurrentWeek();

        Assert.Equal(new DateOnly(2026, 11, 30), after.FirstDay);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), after.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), after.To);
        Assert.Equal(new DateOnly(2026, 11, 23), before.FirstDay);
        Assert.Equal(new DateOnly(2026, 11, 30), midWeek.FirstDay);
    }

    [Fact]
    public async Task TheDigest_IsBuiltOncePerWeekForThoseWhoTurnedItOn_AndNeverForThoseWhoDidNot()
    {
        var alex = SeedProfile("Alex", "StandardUser");
        var bea = SeedProfile("Bea", "StandardUser");
        await Extras().SaveAsync(alex, false, true, null, MondayMorning.AddDays(-14));
        var service = Digests(MondayMorning, new RecentSpy());

        Assert.Equal(1, await service.GenerateDueAsync(default));
        Assert.Equal(0, await service.GenerateDueAsync(default));

        Assert.Single((await service.ListAsync(alex, default)).Digests);
        Assert.Empty((await service.ListAsync(bea, default)).Digests);
        Assert.Equal(1, Count("weekly_digests"));
    }

    [Fact]
    public async Task APersonWhoTurnedTheDigestOnAfterThisWeeksMoment_WaitsForNextWeek()
    {
        var alex = SeedProfile("Alex", "StandardUser");
        await Extras().SaveAsync(alex, false, true, null, MondayMorning.AddHours(1));

        Assert.Equal(0, await Digests(MondayMorning.AddHours(2), new RecentSpy()).GenerateDueAsync(default));
        Assert.Equal(1, await Digests(MondayMorning.AddDays(7), new RecentSpy()).GenerateDueAsync(default));
    }

    [Fact]
    public async Task TheDigest_CountsWhatWasWatchedAndAddedInTheWeek_AndNothingNamesAnyTitle()
    {
        var alex = SeedProfile("Alex", "StandardUser");
        await Extras().SaveAsync(alex, false, true, null, MondayMorning.AddDays(-14));
        var activity = new PersonalActivityRepository(_database);
        var at = new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
        await activity.AddPlaybackAsync(alex, "watch", false, Guid.NewGuid(), at, new(null, null),
            new("Movies", "Secret Title", null, null, null, null, null, null), new(at.AddHours(2), 7200, 100, true));
        var recent = new RecentSpy([
            MondayMorning.AddHours(-1),                // after the week: not counted
            new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)]);
        var service = Digests(MondayMorning, recent);

        await service.GenerateDueAsync(default);

        var digest = Assert.Single((await service.ListAsync(alex, default)).Digests);
        Assert.Equal((1, 120, 1, 2), (digest.WatchedTitles, digest.WatchedMinutes, digest.FinishedTitles, digest.AddedTitles));
        Assert.False(digest.AddedCapped);
        Assert.Equal("2026-11-30", digest.WeekStart);
        Assert.Equal("2026-12-06", digest.WeekEnd);
        using var connection = _database.CreateConnection();
        var stored = connection.ExecuteScalar<string>("SELECT payload_json FROM weekly_digests;");
        Assert.DoesNotContain("Secret Title", stored);
        Assert.Equal(alex, recent.ProfileSeen);
    }

    [Fact]
    public async Task ManyAdditions_AreCountedUpToTheLimit_AndSaySo()
    {
        var alex = SeedProfile("Alex", "StandardUser");
        await Extras().SaveAsync(alex, false, true, null, MondayMorning.AddDays(-14));
        var many = Enumerable.Range(0, WeeklyDigestService.AddedLimit).Select(i => MondayMorning.AddDays(-1).AddMinutes(-i)).ToList();
        var service = Digests(MondayMorning, new RecentSpy(many));

        await service.GenerateDueAsync(default);

        var digest = Assert.Single((await service.ListAsync(alex, default)).Digests);
        Assert.True(digest.AddedCapped);
        Assert.Equal(WeeklyDigestService.AddedLimit, digest.AddedTitles);
    }

    [Fact]
    public async Task OnePersonsDigestFailing_DoesNotStopTheOthers_AndIsTriedAgain()
    {
        var alex = SeedProfile("Alex", "StandardUser");
        var bea = SeedProfile("Bea", "StandardUser");
        await Extras().SaveAsync(alex, false, true, null, MondayMorning.AddDays(-14));
        await Extras().SaveAsync(bea, false, true, null, MondayMorning.AddDays(-14));
        var recent = new RecentSpy { FailFor = alex };
        var service = Digests(MondayMorning, recent);

        Assert.Equal(1, await service.GenerateDueAsync(default));
        Assert.Empty((await service.ListAsync(alex, default)).Digests);
        Assert.Single((await service.ListAsync(bea, default)).Digests);

        recent.FailFor = null;
        Assert.Equal(1, await service.GenerateDueAsync(default));
        Assert.Single((await service.ListAsync(alex, default)).Digests);
    }

    [Fact]
    public async Task AKidsDigest_ReachesTheParentWhoWasChosen_AndTheDigestCardClosesPerViewer()
    {
        var kid = SeedProfile("Kid", "RestrictedProfile");
        var parent = SeedProfile("Parent", "Administrator");
        await Extras().SaveAsync(kid, false, true, parent, MondayMorning.AddDays(-14));
        var service = Digests(MondayMorning, new RecentSpy());
        await service.GenerateDueAsync(default);

        var forParent = Assert.Single((await service.ListAsync(parent, default)).Digests);
        Assert.False(forParent.IsOwn);
        Assert.Equal("Kid", forParent.ProfileName);
        Assert.True(await service.DismissAsync(forParent.Id, parent, default));
        Assert.Empty((await service.ListAsync(parent, default)).Digests);
        Assert.True(Assert.Single((await service.ListAsync(kid, default)).Digests).IsOwn);
    }

    [Fact]
    public async Task TheDigestCard_IsGoneOnceItsConfiguredDayIsOver()
    {
        var alex = SeedProfile("Alex", "StandardUser");
        await Extras().SaveAsync(alex, false, true, null, MondayMorning.AddDays(-14));
        await Digests(MondayMorning, new RecentSpy()).GenerateDueAsync(default);

        Assert.Single((await Digests(MondayMorning.AddHours(20), new RecentSpy()).ListAsync(alex, default)).Digests);
        Assert.Empty((await Digests(MondayMorning.AddHours(30), new RecentSpy()).ListAsync(alex, default)).Digests);
    }

    // ---- A person's switches ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APersonsSwitches_AreOff_UntilTheyAreTurnedOn()
    {
        var alex = SeedProfile("Alex", "StandardUser");

        var settings = Assert.IsType<ProfileExtrasSettingsDto>(await ExtrasService().GetAsync(alex, alex, default));

        Assert.False(settings.ThemeMusicEnabled);
        Assert.False(settings.DigestEnabled);
        Assert.Empty(settings.ParentChoices);
        Assert.Null(await ExtrasService().GetAsync(Guid.NewGuid(), alex, default));
    }

    [Fact]
    public async Task AParentCanChooseWhoAlsoSeesAKidsDigest_ButOnlyAnAdministratorOfTheSameHousehold()
    {
        var household = SeedHousehold();
        var kid = SeedProfile("Kid", "RestrictedProfile", household);
        var parent = SeedProfile("Parent", "Administrator", household, householdAdmin: true);
        var other = SeedProfile("Other", "StandardUser", household);
        var outsider = SeedProfile("Outsider", "Administrator", SeedHousehold(), householdAdmin: true);
        var service = ExtrasService();

        var offered = Assert.IsType<ProfileExtrasSettingsDto>(await service.GetAsync(kid, parent, default));
        Assert.Equal([parent], offered.ParentChoices.Select(choice => choice.ProfileId));

        var refusedOther = await service.SaveAsync(kid, parent, new() { DigestEnabled = true, DigestCopyToProfileId = other }, default);
        var refusedOutsider = await service.SaveAsync(kid, parent, new() { DigestEnabled = true, DigestCopyToProfileId = outsider }, default);
        var accepted = await service.SaveAsync(kid, parent, new() { DigestEnabled = true, DigestCopyToProfileId = parent }, default);

        Assert.NotNull(refusedOther.Problem);
        Assert.NotNull(refusedOutsider.Problem);
        Assert.Equal(parent, accepted.Settings!.DigestCopyToProfileId);
    }

    [Fact]
    public async Task AKidsProfileSavingItsOwnSwitches_KeepsTheParentChoice_AndCannotChangeIt()
    {
        var household = SeedHousehold();
        var kid = SeedProfile("Kid", "RestrictedProfile", household);
        var parent = SeedProfile("Parent", "Administrator", household, householdAdmin: true);
        var service = ExtrasService();
        await service.SaveAsync(kid, parent, new() { DigestEnabled = true, DigestCopyToProfileId = parent }, default);

        var own = await service.SaveAsync(kid, kid, new() { ThemeMusicEnabled = true, DigestEnabled = true, DigestCopyToProfileId = null }, default);

        Assert.True(own.Settings!.ThemeMusicEnabled);
        Assert.Equal(parent, own.Settings.DigestCopyToProfileId);
        Assert.Empty(own.Settings.ParentChoices);
    }

    [Fact]
    public async Task AnAdultProfile_NeverGetsAParentChoice()
    {
        var alex = SeedProfile("Alex", "StandardUser");
        var other = SeedProfile("Other", "Administrator");

        var saved = await ExtrasService().SaveAsync(alex, alex, new() { DigestEnabled = true, DigestCopyToProfileId = other }, default);

        Assert.Null(saved.Settings!.DigestCopyToProfileId);
    }

    [Fact]
    public async Task SavingForAProfileThatDoesNotExist_IsNotFound()
    {
        var result = await ExtrasService().SaveAsync(Guid.NewGuid(), null, new(), default);

        Assert.True(result.NotFound);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------

    private HouseholdMessageService Messages(DateTimeOffset now) =>
        new(new HouseholdMessageRepository(_database), _configuration, new FixedClock(now));

    private WeeklyDigestService Digests(DateTimeOffset now, RecentSpy recent) =>
        new(new WeeklyDigestRepository(_database), Extras(), recent, _configuration, new FixedClock(now),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WeeklyDigestService>.Instance);

    private ProfileExtrasRepository Extras() => new(_database);

    private ProfileExtrasService ExtrasService() => new(Extras(), new ProfileRepository(_database), TimeProvider.System);

    private int Count(string table)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table};");
    }

    private Guid SeedHousehold()
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO households (id, name, created_at) VALUES (@id, @name, @at);",
            new { id, name = "Home " + id.ToString("N")[..6], at = DateTimeOffset.UtcNow.ToString("O") });
        return id;
    }

    private Guid SeedProfile(string name, string role, Guid? household = null, bool householdAdmin = false)
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles(id, display_name, role, created_at, household_id, is_household_admin) VALUES (@id, @name, @role, @at, @household, @admin);",
            new { id, name, role, at = DateTimeOffset.UtcNow.ToString("O"), household, admin = householdAdmin ? 1 : 0 });
        return id;
    }

    public void Dispose()
    {
        _database.Dispose();
        try { File.Delete(_databasePath); }
        catch (IOException) { }
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Folders(params string[] folders) : IThemeFolderSource
    {
        public Task<IReadOnlyList<string>> ResolveFoldersAsync(Guid titleId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(folders);
    }

    private sealed class RecentSpy(IReadOnlyList<DateTimeOffset>? addedAt = null) : IRecentAdditionsSource
    {
        public Guid? FailFor { get; set; }

        public Guid? ProfileSeen { get; private set; }

        public Task<IReadOnlyList<DateTimeOffset>> LoadNewestAddedAtAsync(Guid profileId, int take, CancellationToken ct)
        {
            ProfileSeen = profileId;
            return profileId == FailFor
                ? throw new InvalidOperationException("The catalogue could not be read.")
                : Task.FromResult<IReadOnlyList<DateTimeOffset>>(addedAt ?? []);
        }
    }
}
