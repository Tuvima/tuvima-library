using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    private async Task<NotebookView> NotebookAsync(Guid account)
    {
        var context = HumanContext(account, ProfileOf(account));
        var service = CreateService(context, RealReaders());
        using var services = new ServiceCollection()
            .AddSingleton<IRequestAuthorityResolver>(new RequestAuthorityResolver(_accounts, _applications))
            .AddSingleton(service).BuildServiceProvider();
        context.RequestServices = services;
        var scope = new PlayerCatalogueScope(new HttpContextAccessor { HttpContext = context });
        return await NotebookEndpoints.ReadAsync(scope, new ViewerAccessService(service),
            new NotebookService(new NotebookRepository(_database)), default);
    }

    [Fact]
    public async Task Notebook_TwoProfilesSeeOnlyTheirPrivateSourcesAndExportsHonorRevocation()
    {
        var first = Guid.NewGuid();
        var other = Guid.NewGuid();
        var library = Guid.NewGuid();
        await CreateHumanAsync(first, EveryFeature, new HashSet<Guid>());
        await CreateHumanAsync(other, EveryFeature, new HashSet<Guid>());
        var book = await InsertOwnedWorkWithIdAsync(library, "Example");
        CreditPerson("Identified name", null, book);
        var highlights = new ReaderHighlightRepository(_database);
        foreach (var person in new[] { first, other })
        {
            await highlights.InsertAsync(new ReaderHighlight
            {
                Id = Guid.NewGuid(),
                UserId = ProfileOf(person).ToString("D"),
                AssetId = book.AssetId,
                ChapterIndex = 3,
                StartOffset = 11,
                EndOffset = 15,
                SelectedText = "Selection",
                NoteText = first == person ? "=formula" : "Other household note",
                CreatedAt = DateTime.UtcNow,
            });
        }
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("""
                INSERT INTO audiobook_bookmarks(id,profile_id,work_id,asset_id,position_seconds,end_seconds,label,is_global,created_at)
                VALUES(@id,@profile,@WorkId,@AssetId,12,24,'Private save',0,CURRENT_TIMESTAMP),
                      (@globalId,@profile,@WorkId,@AssetId,5,NULL,'Global',1,CURRENT_TIMESTAMP)
                """, new { id = Guid.NewGuid(), globalId = Guid.NewGuid(), profile = ProfileOf(first), book.WorkId, book.AssetId });
        }

        var view = await NotebookAsync(first);
        Assert.Equal(2, view.Items.Length);
        var highlight = Assert.Single(view.Items, item => item.Origin == "highlight");
        Assert.Contains("Identified name", highlight.PeopleAndTopics);
        Assert.Equal(11, highlight.Original.Position!.StartOffset);
        Assert.Equal(24, Assert.Single(view.Items, item => item.Origin == "bookmark").Original.Position!.EndSeconds);
        Assert.Equal("Other household note", Assert.Single((await NotebookAsync(other)).Items).Details.Note);
        foreach (var format in new[] { "csv", "json", "md" })
        {
            var content = NotebookFile.Create(view, new(format, [highlight.Id])).Text;
            Assert.Contains("formula", content);
            Assert.DoesNotContain("Selection", content);
            Assert.DoesNotContain("Other household note", content);
            Assert.DoesNotContain("Private save", content);
            if (format == "csv")
            {
                Assert.Contains("'=formula", content);
            }
            var all = NotebookFile.Create(view, new(format, IncludeExcerpts: true)).Text;
            Assert.Contains("Selection", all);
            Assert.Contains("Private save", all);
        }
        await HideLibraryFromAsync(first, library);
        Assert.Empty((await NotebookAsync(first)).Items);
    }

    [Fact]
    public async Task Notebook_IdenticalQuotesStayDistinctAndCorrectionPreservesAnUnplacedOriginal()
    {
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var book = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Example");
        var store = new NotebookRepository(_database);
        var hash = store.Hashes([book.AssetId])[book.AssetId];
        var first = new NotebookSave("text", new(Chapter: 2), Excerpt: "Same", Source: "Readest", ExternalId: "one");
        var second = first with { Position = new(Chapter: 5), ExternalId = "two" };
        var third = first with { Position = null, ExternalId = "three", Reference = "opaque" };
        var batch = new NotebookBatch(hash, [first, second, third]);
        Assert.Equal(3, await store.AddAsync(profile, book.AssetId, batch, default));
        Assert.Equal(0, await store.AddAsync(profile, book.AssetId, batch, default));
        var original = Assert.Single(store.List(profile, default), row => row.Placement is null);
        var change = new NotebookChange(original.Origin, original.Revision,
            new("My note", "#abcdef", ["tag"], ["Examples"], new(book.AssetId, hash, new(Chapter: 4))));
        Assert.False(await store.EditAsync(Guid.NewGuid(), book.AssetId, original.Id, change, default));
        Assert.True(await store.EditAsync(profile, book.AssetId, original.Id, change, default));
        Assert.False(await store.EditAsync(profile, book.AssetId, original.Id, change, default));
        var view = await NotebookAsync(account);
        var corrected = Assert.Single(view.Items, row => row.Id == original.Id);
        Assert.Equal("opaque", corrected.Original.Reference);
        Assert.Equal(4, corrected.Placement!.Position.Chapter);
        Assert.DoesNotContain("Same", NotebookFile.Create(view, new("json", IncludeExcerpts: true)).Text);
        using var connection = _database.CreateConnection();
        connection.Execute("UPDATE media_assets SET content_hash='new-edition' WHERE id=@AssetId", new { book.AssetId });
        var changed = await NotebookAsync(account);
        Assert.Equal(3, changed.Items.Length);
        Assert.All(changed.Items, row => Assert.Null(row.Placement));
        Assert.Equal(-1, await store.AddAsync(profile, book.AssetId, batch, default));
        var replacement = batch with { ContentHash = "new-edition" };
        Assert.Equal(3, await store.AddAsync(profile, book.AssetId, replacement, default));
        Assert.Equal(0, await store.AddAsync(profile, book.AssetId, replacement, default));
        Assert.Equal(6, (await NotebookAsync(account)).Items.Length);
    }

    [Fact]
    public async Task Notebook_KoboImportKeepsTheDeliveredHashWhenTheLibraryCopyChanges()
    {
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var book = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Example", "Books");
        var repository = new NotebookRepository(_database);
        var notebook = new NotebookService(repository);
        var deviceHash = new string('a', 64);
        var save = new NotebookSave("text", Source: "Kobo", ContentHash: deviceHash,
            ExternalId: "versioned", Excerpt: "Selection", Reference: "foreign location", Details: new(Note: "Private"));
        var batch = new NotebookBatch(repository.Hashes([book.AssetId])[book.AssetId], [save]);
        Assert.Equal(1, (await notebook.AddAsync(profile, book.AssetId, batch, default)).Count);
        using var db = _database.CreateConnection();
        db.Execute("UPDATE media_assets SET content_hash='replacement' WHERE id=@AssetId", new { book.AssetId });
        Assert.Equal(NotebookWriteStatus.Conflict, (await notebook.AddAsync(profile, book.AssetId, batch, default)).Status);
        var repeated = await notebook.AddAsync(profile, book.AssetId, batch with { ContentHash = "replacement" }, default);
        Assert.Equal(NotebookWriteStatus.Saved, repeated.Status);
        Assert.Equal(0, repeated.Count);
        var view = await NotebookAsync(account);
        var item = Assert.Single(view.Items);
        Assert.Equal(deviceHash, item.OriginalHash);
        Assert.Null(item.Placement);
        Assert.Equal("Private", item.Details.Note);
        Assert.Contains(deviceHash, NotebookFile.Create(view, new("json")).Text);
    }

    [Fact]
    public async Task Notebook_RecallHonorsPlacementProfileAndCopyWithoutReadingNotes()
    {
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var book = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "Example", "Books");
        var asset = book.AssetId;
        var repository = new NotebookRepository(_database);
        var hash = repository.Hashes([asset])[asset];
        var notebook = new NotebookService(repository);
        const string early = "epubcfi(/6/2!/4/4/1:1)";
        const string later = "epubcfi(/6/2!/4/4/1:9)";
        await new ReaderHighlightRepository(_database).InsertAsync(new ReaderHighlight
        {
            Id = Guid.NewGuid(),
            UserId = profile.ToString("D"),
            AssetId = asset,
            ChapterIndex = 0,
            StartOffset = 0,
            EndOffset = 1,
            CfiRange = early,
            SelectedText = "Native",
            CreatedAt = DateTime.UtcNow,
        });
        var written = await notebook.AddAsync(profile, asset, new(hash, [
            new("text", Excerpt: "Unplaced", Reference: early),
            new("text", new(Cfi: early), Excerpt: "Old", ContentHash: "other"),
            new("text", new(Cfi: "epubcfi(/6/2!/4/4,/1:1,/1:9)"), Excerpt: "Later"),
            new("text", new(Cfi: early), Details: new(Note: "Only a note")),
        ]), default);
        Assert.Equal(4, written.Count);
        var service = new PrivateWorldService(_database);
        async Task<string[]> Recall(LensRequest request)
        {
            var view = await service.LensAsync(asset, request, () => Task.FromResult(true),
                () => Task.FromResult(SpoilerLevel.UpToProgress), default);
            return view!.Memory!.Timeline.Select(item => item.Label).Order().ToArray();
        }
        var here = new LensRequest(profile, Locator: early, Recall: true, IncludePassages: true);
        Assert.Equal(["Native"], await Recall(here));
        var originals = repository.List(profile, default);
        foreach (var item in originals.Where(x => x.Original.Excerpt is "Native" or "Unplaced"))
        {
            var cfi = item.Origin == "highlight" ? later : early;
            Assert.Equal(NotebookWriteStatus.Saved, await notebook.EditAsync(profile, asset, item.Id,
                new(item.Origin, item.Revision, new(Note: "Private", Correction: new(asset, hash, new(Cfi: cfi)))), default));
        }
        Assert.Equal(["Unplaced"], await Recall(here));
        Assert.Equal(["Later", "Native", "Unplaced"], await Recall(here with { Locator = later }));
        Assert.Empty(await Recall(here with { Profile = Guid.NewGuid() }));
        Assert.Empty(await Recall(here with { IncludePassages = false }));
        Assert.Empty(await Recall(here with { FollowDevice = "screen" }));
        using var connection = _database.CreateConnection();
        connection.Execute("UPDATE media_assets SET content_hash='replacement' WHERE id=@asset", new { asset });
        Assert.Empty(await Recall(here with { Locator = later }));
        Assert.Equal(5, repository.List(profile, default).Count);
    }

    [Fact]
    public void Notebook_RejectsInvertedRangesAndBoxesOutsideThePage()
    {
        Assert.False(NotebookService.ValidSave(new("time", new(Seconds: 20, EndSeconds: 5))));
        Assert.False(NotebookService.ValidSave(new("panel", new(Page: 2, Region: new(0.9, 0.2, 0.4, 0.3)))));
        Assert.True(NotebookService.ValidSave(new("region", new(Page: 2, Region: new(0.1, 0.2, 0.4, 0.3)))));
        Assert.True(NotebookService.ValidSave(new("music", new(Seconds: 20))));
        Assert.True(NotebookService.ValidSave(new("lens", new(Seconds: 42))));
    }
}
