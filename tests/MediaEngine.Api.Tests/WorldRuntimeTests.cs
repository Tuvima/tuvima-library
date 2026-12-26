using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using MediaEngine.AI.Connections;
using MediaEngine.Api.Endpoints;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

public sealed partial class WorldDraftJourneyTests
{
    private sealed class LocalDraft(WorldDeliveryState state) : WorldDraftRuntime
    {
        internal byte[] Bytes = "Ira captains Dawn."u8.ToArray();
        internal bool On;
        internal int Calls;
        internal int Opens;
        internal Action? During;
        internal override bool Enabled => On;
        internal override DraftCapability Capability(Guid owner, Guid library) => state.Capability;
        internal override WorldDeliveryState Authority(StoryAccount account, WorldFile file) => state;
        internal override WorldCursor Cursor(StoryAccount account, WorldFile file) =>
            new(file, state.Ids, new(state.Sources.Single(), WorldSourceFormat.PlainText,
                Convert.ToHexString(SHA256.HashData(Bytes)), 1), state.PermissionRevision, true, Aligned: true);

        internal override Task<Stream> OpenAsync(WorldCursor cursor, CancellationToken ct)
        {
            Opens++;
            return Task.FromResult<Stream>(new MemoryStream(Bytes));
        }

        internal override Task<HostedReply> SendAsync(DraftBinding binding, Guid attempt, DraftDelivery delivery, CancellationToken ct)
        {
            Calls++;
            During?.Invoke();
            return Task.FromResult(new HostedReply(JsonSerializer.SerializeToElement(new
            {
                version = 2,
                work = "work1",
                continuity = "continuity1",
                rows = new[] { new { evidence = "s1", subject = "individual", relation = "Crew", target = "spacecraft", role = "captain" } }
            }), 0, 0));
        }
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("disabled")]
    [InlineData("mixed")]
    public async Task DraftEndpointRejectsMissingOrConflictingRegistrations(string scenario)
    {
        var services = new ServiceCollection();
        // No evidence or authority is available. The switch must short-circuit before reading either.
        var runtime = new LocalDraft(null!) { On = scenario == "mixed" };
        if (scenario != "absent")
        {
            services.AddSingleton<WorldDraftRuntime>(runtime);
        }
        if (scenario == "mixed")
        {
            services.AddSingleton<IWorldDraftSimulation>(_fake);
        }
        using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var result = await PrivateWorldEndpoints.DraftAsync(http, _asset, new("Preview"), default);
        Assert.Equal("Unavailable", Assert.IsType<WorldDraftView>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value).Stage);
        Assert.Equal("private, no-store", http.Response.Headers.CacheControl.ToString());
        Assert.Equal(0, runtime.Opens + runtime.Calls + _fake.Calls);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("revoked")]
    [InlineData("disabled")]
    [InlineData("wrongProtocol")]
    [InlineData("unread")]
    [InlineData("changed")]
    public async Task SelectedPassageUsesExistingPrivateReview(string scenario)
    {
        Seed();
        if (scenario != "unread")
        {
            using var sql = _db.CreateConnection();
            sql.Execute("INSERT INTO user_states(user_id,asset_id,progress_pct,last_accessed) VALUES(@owner,@asset,55,CURRENT_TIMESTAMP)",
                new { owner = _owner, asset = _asset });
        }
        var first = await Guide(new((await Guide()).Version, Guid.NewGuid(), Name: "Ira", Vessel: "Vale",
            Type: "spacecraft", Role: "crew", Reference: "Manifest", Confirmed: true, Introduction: true));
        var manual = await Guide(new(first.Version, Guid.NewGuid(), Name: "Ned", Vessel: "Dawn",
            Type: "spacecraft", Role: "crew", Reference: "Manifest", Confirmed: true, Introduction: true));
        var from = manual.Links.Single(x => x.Forward && x.Name == "Ira").From;
        var to = manual.Links.Single(x => x.Forward && x.Name == "Ned").To;
        using var store = new PrivateWorldStore(_db);
        var file = store.Candidates(_asset, _owner).Single(x => x.Asset == _asset);
        StoryAccount scope = new(_owner, _library, _work, _work);
        WorldIdentities ids = new(scope, [
            new(from, scope, PrivateWorldService.Types["individual"], "Ira"),
            new(to, scope, PrivateWorldService.Types["spacecraft"], "Dawn")
        ], revision: 2);
        DraftBinding route = new(Destination.LocalServer, "Unsloth", "synthetic", "Unsloth",
            1, 8192, Owner: _owner.ToString(), Version: 2);
        WorldExcerpt excerpt = new(scope, _edition, _asset, file.Hash, Guid.NewGuid(), 1, "Chapter one",
            _clock.Now.AddHours(1), 45, WorldTextKind.Books, WorldTextFormat.Text, "", true, true, true, true, true);
        var runtime = new LocalDraft(new(scope, file, ids, [excerpt], [], new(route, _clock.Now, null),
            new(route, "fixture", scenario == "wrongProtocol" ? "choice" : WorldDelivery.Protocol,
                _clock.Now.AddMinutes(10), true), "fixture", 1, true, true, true));
        Task<WorldDraftView?> Run(WorldDraftCommand command) => new WorldDraftService(_db, runtime, _clock)
            .ExecuteAsync(command.Action == "Configure" ? _library : _asset, command, Owner, Permit, default);

        Assert.Null(await Run(new("Preview", NewEntries: false)));
        runtime.On = true;
        Assert.Equal("Off", (await Run(new("Preview", NewEntries: false)))!.Stage);
        await Run(new("Configure", Enabled: true));
        Assert.NotEqual("Preview", (await Run(new("Preview")))!.Stage);
        Assert.Equal(0, runtime.Opens);
        var preview = await Run(new("Preview", NewEntries: false));
        if (scenario is "wrongProtocol" or "unread")
        {
            Assert.Equal("Evidence", preview!.Reason);
            Assert.Equal(0, runtime.Opens);
            return;
        }
        Assert.Equal("Preview", preview!.Stage);
        Assert.DoesNotContain("CANARY", preview.Preview);
        Assert.Equal(0, runtime.Calls);
        var send = new WorldDraftCommand("Send", preview.Version);
        if (scenario == "changed")
        {
            runtime.Bytes = "Ira captains Dawn.\n\nAnother paragraph."u8.ToArray();
            Assert.Equal("Expired", (await Run(send))!.Stage);
            Assert.Equal(0, runtime.Calls);
            return;
        }
        if (scenario == "disabled")
        {
            runtime.On = false;
            Assert.Null(await Run(send));
            Assert.Equal(0, runtime.Calls);
            return;
        }
        runtime.During = () => _allowed = scenario != "revoked";
        var review = await Run(send);
        Assert.Equal(1, runtime.Calls);
        _allowed = true;
        Assert.Equal(manual.Version, (await Guide()).Version);
        if (scenario == "revoked")
        {
            Assert.Null(review);
            return;
        }
        Assert.Equal("Review", review!.Stage);
        Assert.Equal("Stale", (await Run(send))!.Stage);
        Assert.Equal(1, runtime.Calls);
        var accept = new WorldDraftCommand("Accept", review.Version, From: from, To: to, Reveal: 45, Confirmed: true);
        Assert.Equal("Stale", (await Run(accept with { From = Guid.NewGuid() }))!.Stage);
        var saved = await Run(accept);
        Assert.Equal("Saved", saved!.Stage);
        var after = await Guide();
        Assert.Equal(3, after.Links.Count(x => x.Forward));
        var undone = await Guide(new(after.Version, Guid.NewGuid(), Undo: saved.Receipt, Confirmed: true));
        Assert.Equal(2, undone.Links.Count(x => x.Forward));
    }
}

public sealed partial class WorldDeliveryTests
{
    private sealed class Assistant(WorldQuestionGrant grant) : WorldCompanionRuntime
    {
        internal bool On;
        internal int Calls;
        private bool _used;
        internal override bool Enabled => On;
        internal override WorldQuestionGrant? Consume(CompanionQuestion request, string device)
        {
            if (_used)
            {
                return null;
            }
            _used = true;
            return grant;
        }

        internal override WorldReading Refresh(WorldQuestionGrant grant) => grant.Reading;
        internal override long? ChapterPosition(WorldQuestionGrant grant, int chapter) => null;
        internal override Task<JsonElement?> SendAsync(WorldQuestionGrant grant, object input, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { reference = "f0" }));
        }
    }

    [Theory]
    [InlineData("answer", 1)]
    [InlineData("rewind", 1)]
    [InlineData("change", 1)]
    [InlineData("device", 0)]
    [InlineData("expired", 0)]
    [InlineData("cloud", 0)]
    [InlineData("revoked", 0)]
    public async Task WorldAnswerRequiresCurrentSelectionAndSession(string scenario, int sends)
    {
        var view = View();
        var reading = Reading() with { Playback = view, Position = 4500 };
        var runtime = new Assistant(new(_from, reading, view, "local", 1, "v1",
            _now.AddMinutes(scenario == "expired" ? -1 : 1)));
        var request = new CompanionQuestion(_account.Owner, _account.Work, "Who is the captain?") { WorldApproval = Guid.NewGuid() };
        var calls = 0;
        Task<CompanionPreferences?> Permissions(CancellationToken ct) =>
            Task.FromResult<CompanionPreferences?>(new(_account.Owner, 1, "local", true,
                scenario == "revoked" && ++calls > 1, [new("local", "Server", scenario == "cloud", false)],
                scenario == "change" && runtime.Calls > 0 ? "v2" : "v1"));

        Task<CompanionSessionDto> ReadSession(CancellationToken ct)
        {
            var current = Session();
            return Task.FromResult(scenario == "rewind" && runtime.Calls > 0
                ? current with { Followed = current.Followed! with { PositionSeconds = 0 } } : current);
        }
        Task<WorldAnswer?> Ask(CompanionQuestion q) => runtime.LookupAsync(q,
            scenario == "device" ? "other" : "phone", Permissions, ReadSession, TimeProvider.System, default);
        Assert.Null(await Ask(request));
        runtime.On = true;
        Assert.Null(await Ask(request with { WorldApproval = null }));
        var result = await Ask(request);
        if (scenario == "answer")
        {
            Assert.Equal(_account.Work, result!.Work);
            Assert.Equal(_source, result.Citation.Source);
        }
        else
        {
            Assert.Null(result);
        }
        Assert.Null(await Ask(request));
        Assert.Equal(sends, runtime.Calls);
    }
}
