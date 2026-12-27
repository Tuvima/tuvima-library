using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Dapper;
using MediaEngine.AI.Connections;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

internal sealed class WorldWire : ISecretStore, IDisposable
{
    internal readonly CancellationTokenSource Withdrawal = new();
    internal WorldInstallation? Observed;
    internal WorldReleaseEvidence Report = null!;
    public void Dispose() => Withdrawal.Dispose();
    internal int Posts;
    internal Action? Listed;
    internal Action? Posted;
    internal string? Body;
    public string Encrypt(string plaintext) => throw new InvalidOperationException();
    public string Decrypt(string ciphertext) => throw new InvalidOperationException();

    internal (WorldRuntimeHost, WorldRoutePermit) Create(DatabaseConnection db, StoryAccount account,
        TimeProvider clock, WorldPurpose purpose, WorldTrial trial)
    {
        var service = Guid.NewGuid();
        using var sql = db.CreateConnection();
        sql.Execute("""
            INSERT INTO ai_services(id,name,origin,model,direct) VALUES(@service,@label,'http://127.0.0.1:56123','synthetic',1);
            INSERT INTO ai_service_access VALUES(@service,NULL,unixepoch()+600);
            UPDATE ai_routing SET revision=revision+1,library_default=@label WHERE singleton=1;
            """, new { service, label = service.ToString() });
        var repo = new AiRoutingRepository(db);
        var host = new WorldRuntimeHost(db, repo, new LmStudioClient(() => new WireHandler(this, purpose)), this, clock);
        var now = clock.GetUtcNow();
        var permit = new WorldRoutePermit(purpose, account.Owner, account.Library, service, "Studio", "test-installation",
            purpose == WorldPurpose.Draft ? WorldDelivery.Protocol : WorldRuntimeHost.QuestionProtocol,
            WorldRuntimeHost.Fingerprint(repo.Verified(service.ToString())!), repo.Current().Revision, 32768, now, now.AddMinutes(5));
        Assert.False(host.Active(purpose));
        string digest = WorldDraftPacket.Digest("fixture");
        Observed = new(digest, digest, digest, digest, permit.ServiceRevision, permit.Revision, permit.Context, true, true, true);
        permit = permit with { Installation = WorldDraftPacket.Digest(Observed) };
        int expected = purpose == WorldPurpose.Draft ? 94 : 72;
        WorldPass pass = new(1, 96, 24, 96, expected, expected, expected, 24, 0, 500, 800);
        Report = new(permit, trial, Observed, permit.Protocol, digest, digest, pass, pass with { Number = 2 },
            pass with { Number = 3 }, true, true, true, true, true, true, true);
        var issued = host.Issue(permit, Report, () => Observed, Withdrawal.Token);
        return (host, Assert.IsType<WorldRoutePermit>(issued));
    }

    private sealed class WireHandler(WorldWire wire, WorldPurpose purpose) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Null(request.Headers.Authorization);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/v1/models", request.RequestUri!.AbsolutePath);
                wire.Listed?.Invoke();
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { data = new[] { new { id = "synthetic", owned_by = "llamacpp" } } }) };
            }
            Assert.Equal("/v1/chat/completions", request.RequestUri!.AbsolutePath);
            wire.Posts++;
            wire.Posted?.Invoke();
            wire.Body = await request.Content!.ReadAsStringAsync(ct);
            var content = purpose == WorldPurpose.Question ? """{"reference":"f0"}""" :
                """{"version":2,"work":"work1","continuity":"continuity1","rows":[{"evidence":"s1","subject":"individual","relation":"Crew","target":"spacecraft","role":"captain"}]}""";
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { model = "synthetic", choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content } } } })
            };
        }
    }
}

public sealed partial class WorldDraftJourneyTests
{
    [Theory]
    [InlineData("signed")]
    [InlineData("lost-admin")]
    [InlineData("lost-library")]
    [InlineData("inherit")]
    [InlineData("override")]
    [InlineData("revoke")]
    [InlineData("withdraw")]
    [InlineData("disable")]
    [InlineData("permissions")]
    [InlineData("rotate")]
    [InlineData("replace")]
    [InlineData("late")]
    [InlineData("restore")]
    [InlineData("artifact")]
    [InlineData("release")]
    [InlineData("reselect")]
    [InlineData("source")]
    public async Task LocalConnectionStopsAtReview(string mode)
    {
        Seed();
        using var sql = _db.CreateConnection();
        sql.Execute("INSERT INTO user_states(user_id,asset_id,progress_pct,last_accessed) VALUES(@owner,@asset,55,CURRENT_TIMESTAMP)",
            new { owner = _owner, asset = _asset });
        var first = await Guide(new((await Guide()).Version, Guid.NewGuid(), Name: "Ira", Vessel: "Vale",
            Type: "spacecraft", Role: "crew", Reference: "Manifest", Confirmed: true, Introduction: true));
        var manual = await Guide(new(first.Version, Guid.NewGuid(), Name: "Ned", Vessel: "Dawn",
            Type: "spacecraft", Role: "crew", Reference: "Manifest", Confirmed: true, Introduction: true));
        using var store = new PrivateWorldStore(_db);
        var file = store.Candidates(_asset, _owner).Single(x => x.Asset == _asset);
        StoryAccount scope = new(_owner, _library, _work, _work);
        using var wire = new WorldWire();
        var (host, permit) = wire.Create(_db, scope, _clock, WorldPurpose.Draft,
            new(_work, _edition, _asset, file.Hash));
        Assert.Null(host.Drafts().Access(Guid.NewGuid(), _library));
        var bytes = "Ira captains Dawn."u8.ToArray();
        WorldExcerpt excerpt = new(scope, _edition, _asset, file.Hash, Guid.NewGuid(), 1, "Chapter one",
            _clock.Now.AddHours(1), 45, WorldTextKind.Books, WorldTextFormat.Text, "", true, true, true, true, true);
        WorldPassageRights rights = new(new(excerpt, WorldSourceFormat.PlainText,
            Convert.ToHexString(SHA256.HashData(bytes)), 1), 1, permit.Service, true);
        using var withdrawal = new CancellationTokenSource();
        bool Bind(WorldPassageRights selection) => host.BindPassage(permit, selection, () => _allowed ? selection : null,
            _ => Task.FromResult<Stream>(new MemoryStream(bytes)), withdrawal.Token);
        Assert.False(Bind(rights with { Aligned = false }));
        Assert.False(Bind(rights with { Destination = Guid.NewGuid() }));
        foreach (var denied in new[] { excerpt with { Edition = Guid.NewGuid() }, excerpt with { External = false },
            excerpt with { Reveal = 56 }, excerpt with { Hash = "changed" }, excerpt with { Locked = true } })
        {
            Assert.False(Bind(rights with { Selection = rights.Selection with { Grant = denied } }));
        }
        Assert.True(Bind(rights));
        var actor = new WorldActor(_owner, _library);
        using var services = new ServiceCollection().AddSingleton(host).AddSingleton<TimeProvider>(_clock)
            .AddSingleton<IDatabaseConnection>(_db).AddSingleton<IRequestAuthorityResolver>(actor)
            .AddSingleton(new CatalogueResourceAuthorizationService(_db, actor, actor, actor)).BuildServiceProvider();
        async Task<WorldDraftView?> Run(WorldDraftCommand command)
        {
            var title = command.Action is "Configure" or "Settings" ? _library : _asset;
            if (mode is not ("signed" or "lost-admin" or "lost-library"))
            {
                return await new WorldDraftService(_db, host.Drafts(), _clock)
                    .ExecuteAsync(title, command, Owner, Permit, default);
            }
            var http = new DefaultHttpContext { RequestServices = services };
            var response = await PrivateWorldEndpoints.DraftAsync(http, title, command, default);
            Assert.Equal("private, no-store", http.Response.Headers.CacheControl.ToString());
            return (response as IValueHttpResult)?.Value as WorldDraftView;
        }
        Assert.Equal("Off", (await Run(new("Read")))!.Stage);
        Assert.Equal("Stale", (await Run(new("Configure", Enabled: true, Connection: "cloud")))!.Stage);
        var config = await Run(new("Configure", Enabled: true, Connection: mode == "override" ? permit.Service.ToString() : null));
        Assert.Equal("Studio", Assert.Single(config!.Routes!).Label);
        var preview = await Run(new("Preview", NewEntries: false));
        Assert.Equal("Preview", preview!.Stage);
        Assert.Equal(0, wire.Posts);
        if (mode == "lost-admin")
        {
            wire.Listed = () => actor.Admin = false;
        }
        if (mode == "lost-library")
        {
            wire.Listed = () => actor.Allowed = false;
        }
        if (mode == "revoke")
        {
            wire.Listed = () => host.Revoke(permit.Service);
        }
        if (mode == "withdraw")
        {
            wire.Listed = () => host.ClearPassage(_owner, _asset);
        }
        if (mode == "disable")
        {
            wire.Listed = () => sql.Execute("UPDATE ai_routing SET revision=revision+1,library_default='none'");
        }
        if (mode == "permissions")
        {
            wire.Listed = () => _allowed = false;
        }
        if (mode == "artifact")
        {
            wire.Listed = () => wire.Observed = wire.Observed! with { Artifact = "different" };
        }
        if (mode == "release")
        {
            wire.Listed = wire.Withdrawal.Cancel;
        }
        if (mode == "source")
        {
            wire.Listed = withdrawal.Cancel;
        }
        if (mode == "reselect")
        {
            Assert.True(Bind(rights));
        }
        var send = new WorldDraftCommand("Send", preview.Version);
        if (mode == "restore")
        {
            using var restored = new Library();
            using (var destination = restored.Db.CreateConnection())
            {
                sql.BackupDatabase(destination);
            }
            restored.Db.InitializeSchema();
            var cold = new WorldRuntimeHost(restored.Db, new AiRoutingRepository(restored.Db),
                new LmStudioClient(() => throw new InvalidOperationException()), wire, _clock);
            Assert.False(cold.Active(WorldPurpose.Draft));
            Assert.False(cold.Active(WorldPurpose.Question));
            var result = await new WorldDraftService(restored.Db, cold.Drafts(), _clock)
                .ExecuteAsync(_asset, send, Owner, Permit, default);
            Assert.NotEqual("Review", result?.Stage);
            var kept = await new PrivateWorldService(restored.Db).ExecuteAsync(_asset, null, Owner, Permit, default);
            Assert.Equal(manual.Version, kept!.Version);
            Assert.Equal(0, wire.Posts);
            return;
        }
        if (mode == "rotate")
        {
            wire.Listed = () => sql.Execute("UPDATE ai_service_access SET protected_key='synthetic-rotation' WHERE service_id=@Service", new { permit.Service });
        }
        if (mode == "replace")
        {
            wire.Listed = () => sql.Execute("UPDATE ai_services SET model='replacement' WHERE id=@Service", new { permit.Service });
        }
        if (mode == "late")
        {
            wire.Posted = () => host.Revoke(permit.Service);
        }
        var review = await Run(send);
        _allowed = true;
        Assert.Equal(manual.Version, (await Guide()).Version);
        if (mode is "lost-admin" or "lost-library" or "revoke" or "withdraw" or "disable" or "permissions" or "rotate" or "replace" or "late" or "artifact" or "release" or "reselect" or "source")
        {
            Assert.NotEqual("Review", review?.Stage);
            Assert.NotEqual("Review", (await Run(send))?.Stage);
            Assert.Equal(mode == "late" ? 1 : 0, wire.Posts);
            return;
        }
        Assert.Equal("Review", review!.Stage);
        Assert.NotEqual("Preview", (await Run(new("Preview", review.Version, NewEntries: false)))?.Stage);
        Assert.Equal("Stale", (await Run(send))!.Stage);
        Assert.Equal(1, wire.Posts);
        Assert.Equal(1, (await Run(new("Settings")))!.LocalAttempts);
        Assert.DoesNotContain(_owner.ToString(), wire.Body);
        Assert.DoesNotContain("Ned", wire.Body);
        var saved = await Run(new("Accept", review.Version, From: manual.Links.Single(x => x.Name == "Ira").From,
            To: manual.Links.Single(x => x.Name == "Ned").To, Reveal: 45, Confirmed: true));
        Assert.Equal("Saved", saved!.Stage);
        var after = await Guide();
        Assert.Equal(3, after.Links.Count(x => x.Forward));
        var undone = await Guide(new(after.Version, Guid.NewGuid(), Undo: saved.Receipt, Confirmed: true));
        Assert.Equal(2, undone.Links.Count(x => x.Forward));
    }
}

public sealed partial class WorldDeliveryTests
{
    [Theory]
    [InlineData("answer")]
    [InlineData("changed")]
    [InlineData("detach")]
    [InlineData("rewind")]
    [InlineData("late-revoke")]
    [InlineData("late-detach")]
    [InlineData("late-preference")]
    [InlineData("late-rights")]
    [InlineData("late-release")]
    [InlineData("late-edition")]
    public async Task QuestionConfirmationCoversOneVisibleProjection(string mode)
    {
        using var library = new WorldDraftJourneyTests.Library();
        using var wire = new WorldWire();
        var (host, permit) = wire.Create(library.Db, _account, TimeProvider.System, WorldPurpose.Question,
            new(_account.Work, _edition, _asset, "content-hash"));
        var view = View();
        var reading = Reading() with { Playback = view, Position = 4500 };
        var request = new CompanionQuestion(_account.Owner, _account.Work, "Who is the captain?");
        CompanionPreferences prefs = new(_account.Owner, 1, "inherit", true, false, [new("inherit", "Studio", false, false)], "v1");
        var session = Session();
        Assert.Null(host.Preview(request, view.Device, prefs, session));
        using var withdrawal = new CancellationTokenSource();
        WorldGuideRights rights = new(_account, _edition, _asset, _from, view, reading.Session.Revision,
            reading.Session.Access, permit.Service, _now.AddMinutes(2));
        bool Publish(WorldGuideRights grant) => host.PublishGuide(permit, grant, () => grant, () => reading,
            _ => null, withdrawal.Token);
        Assert.False(Publish(rights with { Edition = Guid.NewGuid() }));
        Assert.False(Publish(rights with { Until = _now.AddMinutes(-1) }));
        Assert.False(Publish(rights with { Access = 0 }));
        Assert.False(Publish(rights with { Destination = Guid.NewGuid() }));
        Assert.True(Publish(rights));
        Assert.Null(host.Preview(request, view.Device, prefs with { NeedsReview = true }, session));
        var preview = Assert.IsType<CompanionPreview>(host.Preview(request, view.Device, prefs, session));
        Assert.NotEmpty(preview.Facts);
        Assert.Equal(0, wire.Posts);
        if (mode == "detach")
        {
            wire.Listed = () => host.Detach(_account.Owner, view.Device, _account.Work);
        }
        if (mode == "rewind")
        {
            wire.Listed = () => session = session with { Followed = session.Followed! with { PositionSeconds = 0 } };
        }
        wire.Posted = mode switch
        {
            "late-rights" => withdrawal.Cancel,
            "late-release" => wire.Withdrawal.Cancel,
            "late-edition" => () => reading = reading with { Edition = Guid.NewGuid() },
            "late-revoke" => () => host.Revoke(permit.Service),
            "late-detach" => () => host.Detach(_account.Owner, view.Device, _account.Work),
            "late-preference" => () => prefs = prefs with { NeedsReview = true },
            _ => null
        };
        Task<WorldAnswer?> Ask(string question) => host.Questions().LookupAsync(request with { WorldApproval = preview.Approval, Question = question },
            view.Device, _ => Task.FromResult<CompanionPreferences?>(prefs), _ => Task.FromResult(session), TimeProvider.System, default);
        var result = await Ask(mode == "changed" ? "Other" : request.Question);
        Assert.Null(await Ask(request.Question));
        Assert.Equal(mode == "answer" || wire.Posted != null ? 1 : 0, wire.Posts);
        if (mode == "answer")
        {
            Assert.Equal(preview.Facts[0], result!.Statement);
            Assert.Equal(_source, result.Citation.Source);
            Assert.DoesNotContain(_account.Owner.ToString(), wire.Body);
        }
        else
        {
            Assert.Null(result);
        }
    }
}
