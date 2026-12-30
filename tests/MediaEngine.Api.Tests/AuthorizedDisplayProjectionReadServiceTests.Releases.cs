using MediaEngine.Api.Security;
using MediaEngine.Application.Notifications;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task Releases_ObserveOnlyAuthorizedCreditsAndNeverSendPrivateAlertsToAnotherProfile()
    {
        var account = Guid.NewGuid();
        var other = Guid.NewGuid();
        var library = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        await CreateHumanAsync(other, EveryFeature, new HashSet<Guid>());
        var title = await InsertOwnedWorkWithIdAsync(library, "First");
        var person = CreditPerson("Performer", null, title);
        var repository = new ReleaseRepository(_database);
        var first = ProfileOf(account);
        var now = new DateTimeOffset(2027, 1, 4, 12, 0, 0, TimeSpan.Zero);
        async Task<ReleaseFeed> Refresh(Guid user, ReleaseAction action)
        {
            var id = ProfileOf(user);
            var access = new ViewerAccessService(CreateService(HumanContext(user, id), RealReaders()));
            var works = await access.GetVisibleWorksAsync();
            var data = repository.Sources(id, works.Select(w => w.AssetId), [], [], default);
            var feed = ReleaseTimeline.Build(works, [], data, false, SpoilerLevel.UpToProgress, DateOnly.FromDateTime(now.Date));
            var changes = ReleaseAlerts.Validate(feed, action)!;
            return await repository.UpdateAsync(id, changes, (stored, previous) =>
                ReleaseAlerts.Project(feed, action, changes, stored, previous, now, new()), default);
        }

        var action = new ReleaseAction("Refresh");
        var initial = await Refresh(account, action);
        var topic = Assert.Single(initial.Topics, row => row.Key == $"person:{person:D}");
        Assert.False(topic.Following);
        var subscribed = await Refresh(account, new("Follow", topic.Key));
        Assert.DoesNotContain(subscribed.Items, row => row.Alert != null);
        Assert.Contains(subscribed.Topics, row => row.Key == topic.Key && row.Following);
        var independent = await Refresh(other, action);
        Assert.DoesNotContain(independent.Topics, row => row.Following);
        await HideLibraryFromAsync(account, library);
        var hidden = await Refresh(account, action);
        Assert.Empty(hidden.Items);
        Assert.Empty(hidden.Topics);
        Assert.Null(ReleaseAlerts.Validate(hidden, new("Follow", topic.Key)));
        Assert.NotEqual(first, ProfileOf(other));
    }

    [Fact]
    public void Releases_HonorMissingItemChoiceAndMergeCopiesWithoutTreatingAnAnnouncementAsAvailable()
    {
        var series = Guid.NewGuid();
        var work = new DisplayWorkRow
        {
            WorkId = Guid.NewGuid(),
            AssetId = Guid.NewGuid(),
            MediaType = "Books",
            CollectionId = series,
            Title = "First",
            IdentityQid = "Q1",
            Year = "2022"
        };
        var collection = new CollectionManagementCatalogDto { Id = series, Name = "Series", GroupType = "series" };
        var entry = new ReleaseManifest
        {
            Collection = series,
            Qid = "Q2",
            Series = "Q10",
            Title = "Second",
            Media = "Books",
            Date = "2028",
            Scope = "Supplementary",
            Ownership = "Missing"
        };
        var evidence = new ReleaseSources([], [new() { Asset = work.AssetId, Progress = 40, Adaptation = true }],
            [entry, entry], [], [], []);
        ReleaseFeed Read(bool child) => ReleaseTimeline.Build([work], [collection], evidence, child, SpoilerLevel.Strict, new(2027, 1, 4));
        var own = Assert.Single(Read(false).Items);
        Assert.Equal("InProgress", own.Progress);
        Assert.False(own.Adaptation);
        evidence.Missing[("books", series.ToString("D"))] = true;
        Assert.Single(Read(true).Items);
        var visible = Read(false);
        Assert.Equal(2, visible.Items.Length);
        var missing = Assert.Single(visible.Items, row => row.Work == null);
        Assert.Equal("Dated", missing.Stage);
        Assert.True(missing.Uncertain && missing.Optional);
        Assert.NotNull(ReleaseAlerts.Validate(visible, new("Wish", missing.Key)));
        Assert.Null(ReleaseAlerts.Validate(visible, new("Wish", own.Key)));
        Assert.Null(ReleaseAlerts.Validate(visible, new("Acquire", missing.Key)));
    }

    [Fact]
    public void Releases_CadenceQuietHoursDateChangesAndWishFulfillmentAreIndependentOfProgress()
    {
        var topic = new ReleaseTopic("series", "Series", "Stories", [], false, true, false);
        var item = new ReleaseItem("book", "Story", "books", "Library", "GB", "2028-01-07",
            false, "Dated", null, "NotStarted", [topic.Key]);
        var settings = new ReleaseSettings("Immediate", "Daily", "Immediate");
        var start = new DateTimeOffset(2027, 1, 4, 12, 0, 0, TimeSpan.Zero);
        ReleasePreference[] following = [new("topic", topic.Key, "Follow")];
        var prior = new ReleaseStatus(item.Key, "2027-12-10", null, false, false, null, null);
        ReleaseItem Review(DateTimeOffset now, ReleaseStatus previous, ReleaseTopic subject, ReleaseSettings preferences,
            bool quiet = false, bool wished = false)
        {
            ReleasePreference[] choices = wished ? [new("wish", item.Key, "Wish")] : following;
            var feed = new ReleaseFeed([subject], [wished ? item with { Work = Guid.NewGuid() } : item], preferences);
            var result = ReleaseAlerts.Project(feed, new("Refresh"), [], choices, [previous], now,
                new() { QuietHoursEnabled = quiet, QuietStart = "10:00", QuietEnd = "14:00" });
            return Assert.Single(result.Feed.Items);
        }

        var first = Review(start, prior, topic, settings);
        Assert.Equal("Changed", first.Alert);
        Assert.Equal(prior.Date, first.PreviousDate);
        Assert.Null(Review(start, prior, topic, settings, quiet: true).Alert);
        Assert.Equal("Available", Review(start, prior, topic, settings, wished: true).Alert);
        var pending = new ReleaseStatus(item.Key, item.Date, prior.Date, false, false, "Changed", start.ToString("O"));
        var creator = topic with { Kind = "Creator" };
        Assert.Null(Review(start, pending, creator, settings).Alert);
        Assert.Equal("Changed", Review(start.AddDays(1), pending, creator, settings).Alert);
        var weekly = settings with { Following = "Weekly" };
        Assert.Null(Review(start.AddDays(6), pending, topic, weekly).Alert);
        Assert.Equal("Changed", Review(start.AddDays(7), pending, topic, weekly).Alert);
        Assert.Null(Review(start.AddDays(7), pending, topic, settings with { Following = "Off" }).Alert);
    }
}
