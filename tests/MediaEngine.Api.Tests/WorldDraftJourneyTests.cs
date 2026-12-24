using System.Text.Json;
using Dapper;
using MediaEngine.AI.Connections;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Api.Tests;

public sealed class WorldDraftJourneyTests : IClassFixture<WorldDraftJourneyTests.Library>
{
    public sealed class Library : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"world-b-{Guid.NewGuid():N}.db");
        public readonly DatabaseConnection Db;
        public Library()
        {
            DapperConfiguration.Configure();
            Db = new DatabaseConnection(_path);
            Db.InitializeSchema();
        }
        public void Dispose()
        {
            Db.Dispose();
            TestTemp.ReleaseSqlitePool(_path);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(_path + suffix);
            }
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fake(WorldDraftSimulation inner) : IWorldDraftSimulation
    {
        public int Calls;
        public Guid LastAttempt;
        public Func<Task>? During { get; set; }
        public Func<HostedReply, HostedReply>? Change { get; set; }
        public DraftAccess? Access(Guid owner, Guid library) => inner.Access(owner, library);
        public IReadOnlyList<GrantedConnection> Evidence(WorldFile file) => inner.Evidence(file);
        public async Task<HostedReply> SimulateAsync(DraftBinding binding, Guid attempt, DraftDelivery delivery, CancellationToken ct)
        {
            LastAttempt = attempt;
            Interlocked.Increment(ref Calls);
            if (During != null)
            {
                await During();
            }

            var reply = await inner.SimulateAsync(binding, attempt, delivery, ct);
            return Change == null ? reply : Change(reply);
        }
    }

    private readonly Guid _owner = Guid.NewGuid(), _library = Guid.NewGuid(), _asset = Guid.NewGuid(), _work = Guid.NewGuid(), _edition = Guid.NewGuid();
    private readonly Clock _clock = new();
    private readonly DatabaseConnection _db;
    private readonly GrantedConnection _grant;
    private readonly WorldDraftSimulation.Fixture _fixture;
    private Fake _fake;
    private bool _allowed = true;

    public WorldDraftJourneyTests(Library library)
    {
        _db = library.Db;
        _grant = new(_asset, _asset.ToString(), _edition, _work, Guid.NewGuid(), 1, _clock.Now.AddDays(10), "Chapter one", "The officer serves aboard the vessel.",
            "Holden", "individual", "Crew", "Canterbury", "spacecraft", "executive_officer", External: true);
        _fixture = new(_owner, _library, "builtin", 4720000, _clock.Now, [_grant]);
        _fake = new(new(_fixture));
    }

    private void Seed(string media = "Books")
    {
        using var sql = _db.CreateConnection();
        sql.Execute("""
            INSERT INTO profiles(id,display_name,created_at) VALUES(@owner,'PRIVATE-CANARY',datetime('now'));
            INSERT INTO works (id,media_type,wikidata_match_locked) VALUES (@work,@media,1);
            INSERT INTO editions (id,work_id) VALUES (@edition,@work);
            INSERT INTO media_assets (id,edition_id,library_id,content_hash,file_path_root)
                VALUES (@asset,@edition,@library,@hash,@path);
            """, new { owner = _owner, work = _work, media, edition = _edition, hash = _asset.ToString(), path = "PATH-CANARY" + _asset, asset = _asset, library = _library.ToString() });
    }

    private Task<Guid?> Owner() => Task.FromResult<Guid?>(_owner);
    private Task<bool> Permit(Guid asset) => Task.FromResult(_allowed && asset == _asset);
    private Task<WorldDraftView?> Invoke(WorldDraftCommand command) => new WorldDraftService(_db, _fake, _clock)
        .ExecuteAsync(command.Action is "Configure" or "Settings" ? _library : _asset, command, Owner, Permit, default);
    private async Task<WorldDraftView> Call(WorldDraftCommand command) => Assert.IsType<WorldDraftView>(await Invoke(command));
    private async Task<PrivateWorld> Guide(CrewEdit? edit = null) => Assert.IsType<PrivateWorld>(
        await new PrivateWorldService(_db).ExecuteAsync(_asset, edit, Owner, Permit, default));

    public static IEnumerable<object[]> Matrix() =>
        from route in WorldDraftSimulation.Connections.Append("Off")
        from title in new[] { "Ferrari", "Shawshank", "Expanse", "Glass Vale", "Episode", "Spider-Man", "Story album", "Piano Studies" }
        select new object[] { route, title };

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task ApprovalReviewSaveRestartAndUndo(string route, string title)
    {
        var (media, name, subject, relation, target, type, role) = title switch
        {
            "Ferrari" => ("Movies", "Portrayed Enzo", "individual", "Member", "Scuderia Ferrari", "organization", null),
            "Shawshank" => ("Movies", "Andy", "individual", "LivesIn", "Shawshank", "place", null),
            "Expanse" => ("Books", "Holden", "individual", "Crew", "Canterbury", "spacecraft", "executive_officer"),
            "Glass Vale" => ("Audiobooks", "Iria", "individual", "Protects", "Ember", "dragon", null),
            "Episode" => ("TV", "Naomi", "individual", "Crew", "Rocinante", "spacecraft", "crew"),
            "Spider-Man" => ("Comics", "Peter", "individual", "LivesIn", "New York City", "place", null),
            _ => ("Music", "The crossing", "event", "TakesPlace", "Glass Vale", "valley", null)
        };
        Seed(media);
        var empty = title == "Piano Studies";
        _fake = new(new(_fixture with
        {
            Evidence = [_grant with {Name=name,Subject=subject,Relation=relation,Target=target,
            Type=type,Role=role,Statement=empty?"[empty] Track listing only":$"{name} {relation} {target}"}]
        }));
        Assert.False((await Call(new("Settings"))).Enabled);
        Assert.Equal("Off", (await Call(new("Preview"))).Stage);
        Assert.Equal(0, _fake.Calls);
        var before = await Guide();
        Assert.Empty(before.Links);
        if (route == "Off")
        {
            return;
        }

        await Call(new("Configure", Connection: route, Enabled: true));
        var preview = await Call(new("Preview"));
        Assert.Equal("Preview", preview.Stage);
        Assert.Equal(route, preview.Route!.Id);
        Assert.DoesNotContain("CANARY", preview.Preview);
        Assert.DoesNotContain(_asset.ToString(), preview.Preview);
        Assert.Equal(4720000, preview.Remaining);
        Assert.Equal(route is "OpenAI" or "Claude" or "Gemini", preview.Ceiling > 0);
        Assert.Equal(0, _fake.Calls);
        var send = new WorldDraftCommand("Send", preview.Version);
        var result = await Call(send);
        Assert.Equal(empty ? "Empty" : "Review", result.Stage);
        Assert.Equal("Stale", (await Call(send)).Stage);
        Assert.Equal(1, _fake.Calls);
        Assert.Equal(preview.Ceiling > 0, result.Remaining < preview.Remaining);
        Assert.Equal(before.Version, (await Guide()).Version);
        if (empty) { Assert.Empty(result.Rows!); return; }
        Assert.Equal(target, Assert.Single(result.Rows!).Target);
        var hidden = await Call(new("Dismiss", result.Version));
        Assert.True(Assert.Single((await Call(new("Read"))).Rows!).Dismissed);
        var review = await Call(new("Restore", hidden.Version));
        Assert.Empty((await Guide()).Links);
        var accept = new WorldDraftCommand("Accept", review.Version, Confirmed: true);
        var saved = await Call(accept);
        Assert.Equal("Saved", saved.Stage);
        Assert.NotNull(saved.Receipt);
        Assert.Equal(saved.Receipt, (await Call(accept)).Receipt);
        var after = await Guide();
        Assert.Equal(2, after.Links.Length);
        var link = Assert.Single(after.Links, x => x.Forward);
        Assert.Equal((name, relation, target), (link.Name, link.Relation, link.Target));
        Assert.Contains(route, link.Origin);
        Assert.Equal(link.From, Assert.Single(after.Links, x => !x.Forward).To);
        Assert.Empty((await Guide(new(after.Version, Guid.NewGuid(), Undo: saved.Receipt, Confirmed: true))).Links);
        Assert.Equal(1, _fake.Calls);
    }

    [Fact]
    public async Task GrantsAreIndependentAndApprovalIsBoundToRevisionAndOwner()
    {
        Seed();
        var pref = await Call(new("Configure", Enabled: true));
        Assert.Null(await new WorldDraftService(_db, _fake, _clock).ExecuteAsync(_asset, new("Read"),
            () => Task.FromResult<Guid?>(Guid.NewGuid()), Permit, default));
        Assert.Equal("Stale", (await Call(new("Configure", pref.Version, "OpenClaw", true))).Stage);
        foreach (var denied in new[]{_grant with {Public=false},_grant with {Retain=false},_grant with {Display=false},
            _grant with {Local=false},_grant with {Locked=true},_grant with {Hash="replacement"},_grant with {Edition=Guid.NewGuid()},
            _grant with {Continuity=Guid.NewGuid()},_grant with {Reveal=50},_grant with {Expires=_clock.Now},_grant with {Role="invented"},
            _grant with {Type="ship"},_grant with {Type="container"},_grant with {Statement=new string('x',501)}})
        {
            _fake = new(new(_fixture with { Evidence = [denied] }));
            Assert.Null((await Call(new("Preview"))).Preview);
        }
        _fake = new(new(_fixture with { Evidence = [_grant with { External = false }] }));
        foreach (var id in new[] { "Unsloth", "LM Studio", "Claude", "Gemini", "OpenAI", "Onyx", "OpenClaw" })
        {
            Assert.Null((await Call(new("Preview", Connection: id))).Preview);
        }

        var preview = await Call(new("Preview"));
        Assert.Equal("Preview", preview.Stage);
        _fake = new(new(_fixture with { Generation = 2 }));
        Assert.Equal("Expired", (await Call(new("Send", preview.Version))).Stage);
        var next = await Call(new("Preview", preview.Version));
        _clock.Now = _clock.Now.AddMinutes(3);
        Assert.Equal("Expired", (await Call(new("Send", next.Version))).Stage);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Empty((await Call(new("Settings"))).Routes!);
        Assert.Equal(0, _fake.Calls);
        Assert.Empty((await Guide()).Links);
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("citation")]
    [InlineData("duplicate")]
    [InlineData("wrong-scope")]
    [InlineData("oversize")]
    [InlineData("tool")]
    [InlineData("unsupported")]
    [InlineData("lost")]
    [InlineData("revoked")]
    public async Task BrokenOrUncertainDeliveryCannotWrite(string mode)
    {
        Seed();
        await Call(new("Configure", Connection: "OpenAI", Enabled: true));
        var preview = await Call(new("Preview"));
        _fake.During = () =>
        {
            if (mode == "lost")
            {
                throw new TimeoutException("CANARY");
            }

            if (mode == "revoked")
            {
                _allowed = false;
            }

            return Task.CompletedTask;
        };
        _fake.Change = reply =>
        {
            var json = reply.Value!.Value.GetRawText();
            var bad = mode switch
            {
                "schema" => json.Replace("\"version\":2", "\"version\":1"),
                "citation" => json.Replace("s1", "s999"),
                "duplicate" => json.Insert(1, "\"version\":2,"),
                "wrong-scope" => json.Replace("work1", "work2"),
                "oversize" => json.Replace("s1", new string('x', 33000)),
                "tool" => json.Insert(1, "\"tool\":\"https://invalid.example/\","),
                "unsupported" => json.Replace("Crew", "LivesIn"),
                _ => json
            };
            return reply with { Value = JsonSerializer.Deserialize<JsonElement>(bad) };
        };
        var response = await Invoke(new("Send", preview.Version));
        if (mode == "revoked") { Assert.Null(response); _allowed = true; }
        else
        {
            Assert.Equal(mode == "unsupported" ? "Empty" : "Failed", response!.Stage);
            Assert.Empty(response.Rows!);
            Assert.True(response.Remaining < preview.Remaining);
            Assert.Equal(mode == "lost", preview.Remaining - response.Remaining == preview.Ceiling);
            if (mode == "unsupported")
            {
                Assert.Equal(1, response.Excluded);
            }

            if (mode == "lost")
            {
                var service = new WorldDraftService(_db, _fake, _clock);
                Assert.Null((await Call(new("Preview", response.Version))).Preview);
                for (int i = 0; i < 2; i++)
                {
                    await service.ReconcileAsync(_owner, "2026-12", _fake.LastAttempt, new(null, 32, 5));
                }

                Assert.Equal(preview.Remaining - HostedTariff.Get("OpenAI").Price(32, 5),
                    (await Call(new("Preview", response.Version))).Remaining);
            }
        }
        Assert.Equal(1, _fake.Calls);
        Assert.Empty((await Guide()).Links);
    }

    [Fact]
    public async Task DuplicateDispatchRollbackAndRetry()
    {
        Seed();
        await Call(new("Configure", Enabled: true));
        var preview = await Call(new("Preview"));
        var send = new WorldDraftCommand("Send", preview.Version);
        _fake.During = async () => Assert.Equal("Stale", (await Call(send)).Stage);
        var review = await Call(send);
        Assert.Equal("Review", review.Stage);
        var accept = new WorldDraftCommand("Accept", review.Version, Confirmed: true);
        Assert.Equal("Invalid", (await Call(accept with { Target = "Other" })).Stage);
        using var sql = _db.CreateConnection();
        sql.Execute("CREATE TRIGGER draft_break AFTER INSERT ON private_world_changes BEGIN SELECT RAISE(ABORT,'interrupted'); END;");
        try { await Assert.ThrowsAsync<SqliteException>(() => Call(accept)); }
        finally { sql.Execute("DROP TRIGGER draft_break"); }
        Assert.Empty((await Guide()).Links);
        Assert.Equal(review.Version, (await Call(new("Read"))).Version);
        var saved = await Call(accept);
        Assert.NotNull(saved.Receipt);
        Assert.Equal(saved.Receipt, (await Call(accept)).Receipt);
        Assert.Equal(1, _fake.Calls);
        Assert.Equal(2, (await Guide()).Links.Length);
    }

    [Fact]
    public async Task AliasMustBindToTheExistingCraftAndUndoPreservesIndependentEvidence()
    {
        Seed();
        var before = await Guide();
        var manual = await Guide(new(before.Version, Guid.NewGuid(), Name: "Naomi", Vessel: "Canterbury",
            Type: "spacecraft", Role: "crew", Reference: "Manifest", Confirmed: true, Introduction: true));
        var vessel = Assert.Single(manual.Links, x => x.Forward).To;
        _fake = new(new(_fixture with { Evidence = [_grant with { Alias = "The Canterbury" }] }));
        await Call(new("Configure", Enabled: true));
        var review = await Call(new("Send", (await Call(new("Preview"))).Version));
        var proposal = Assert.Single(review.Rows!);
        Assert.Equal(vessel, Assert.Single(proposal.Matches).Id);
        Assert.Equal("The Canterbury", proposal.Target);
        var accept = new WorldDraftCommand("Accept", review.Version, Target: proposal.Target, Confirmed: true);
        Assert.Equal("Invalid", (await Call(accept)).Stage);
        Assert.Equal(manual.Version, (await Guide()).Version);
        var saved = await Call(accept with { Target = "Canterbury", To = vessel });
        var both = await Guide();
        Assert.Equal(4, both.Links.Length);
        Assert.All(both.Links.Where(x => x.Forward), link => Assert.Equal(vessel, link.To));
        var undone = await Guide(new(both.Version, Guid.NewGuid(), Undo: saved.Receipt, Confirmed: true));
        Assert.Equal(manual.Links, undone.Links);
        Assert.Equal(1, _fake.Calls);
    }

    [Fact]
    public async Task ReplacingAFileOrChangingSettingsInvalidatesTheReview()
    {
        Seed();
        var enabled = await Call(new("Configure", Enabled: true));
        var preview = await Call(new("Preview", Connection: "LM Studio"));
        Assert.Null((await Call(new("Settings"))).Connection);
        var review = await Call(new("Send", preview.Version));
        Assert.Single(review.Rows!);
        using var sql = _db.CreateConnection();
        sql.Execute("UPDATE media_assets SET content_hash='replacement' WHERE id=@asset", new { asset = _asset });
        Assert.Null((await Call(new("Read"))).Rows);
        Assert.Equal("Expired", (await Call(new("Accept", review.Version, Confirmed: true))).Stage);
        sql.Execute("UPDATE media_assets SET content_hash=@hash WHERE id=@asset", new { asset = _asset, hash = _grant.Hash });
        var disabled = await Call(new("Configure", enabled.Version, Enabled: false));
        Assert.Equal("Off", (await Call(new("Read"))).Stage);
        await Call(new("Configure", disabled.Version, Enabled: true));
        Assert.Equal("Expired", (await Call(new("Read"))).Stage);
        Assert.Empty((await Guide()).Links);
        Assert.Equal(1, _fake.Calls);
    }
}
