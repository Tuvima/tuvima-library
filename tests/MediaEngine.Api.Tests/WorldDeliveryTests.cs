using System.Collections.Frozen;
using System.Text.Json;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class WorldDeliveryTests
{
    private readonly StoryAccount _account = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private readonly Guid _asset = Guid.NewGuid(), _edition = Guid.NewGuid(), _source = Guid.NewGuid();
    private readonly Guid _from = Guid.NewGuid(), _to = Guid.NewGuid();
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    private WorldDeliveryState State(string media = "Books", string text = "Ira captains Dawn.",
        string target = "spacecraft", string kind = "Text", string subject = "individual")
    {
        var ids = new WorldIdentities(_account, [
            new(_from, _account, PrivateWorldService.Types[subject], "Ira", Alias: "The Pilot"),
            new(_to, _account, PrivateWorldService.Types[target], "Dawn")
        ], revision: 2);
        var file = new WorldFile
        {
            Asset = _asset,
            Work = _account.Work,
            Edition = _edition,
            Hash = "content-hash",
            Media = media,
            Library = _account.Library.ToString(),
            Position = 55
        };
        var binding = new DraftBinding(Destination.LocalServer, "Unsloth", "synthetic", "Unsloth",
            1, 8192, Owner: _account.Owner.ToString(), Version: 2);
        WorldExcerpt excerpt = new(_account, _edition, _asset, file.Hash, _source, 3, "Private citation",
            _now.AddHours(1), 45, Enum.Parse<WorldTextKind>(media), Enum.Parse<WorldTextFormat>(kind),
            text, true, true, true, true, true);
        return new(_account, file, ids, [excerpt], [], new(binding, _now, null),
            new(binding, "fixture", WorldDelivery.Protocol, _now.AddMinutes(30), true), "fixture", 7, true, true, true);
    }

    [Theory]
    [InlineData("Books", "Paragraph", "<p>The Pilot <em>captains</em> Dawn.</p>", "individual", "spacecraft", "Crew")]
    [InlineData("Movies", "Cue", "00:00:01,000 --> 00:00:04,500\nIra lives in Dawn.", "individual", "place", "LivesIn")]
    [InlineData("TV", "Cue", "00:00:01.000 --> 00:00:04.500\nIra is a member of Dawn.", "individual", "guild", "Member")]
    [InlineData("Comics", "Text", "Ira belongs to the species Dawn.", "dragon", "mythical", "Species")]
    [InlineData("Audiobooks", "Text", "Ira captains Dawn.", "individual", "sailboat", "Crew")]
    [InlineData("Books", "Text", "Ira captains Dawn in this version, while the novel omits Dawn.", "individual", "submarine", "Crew")]
    [InlineData("Books", "Text", "Ira captains Dawn.", "individual", "airship", "Crew")]
    [InlineData("Music", "Text", "Ira uses Dawn.", "individual", "object", "Uses")]
    [InlineData("Comics", "Text", "Ira casts Dawn.", "individual", "spell", "Uses")]
    [InlineData("Movies", "Text", "Ira takes place at Dawn.", "event", "valley", "TakesPlace")]
    [InlineData("Books", "Text", "Ira depicts Dawn.", "figurine", "individual", "Depicts")]
    public void CrossMediaEvidenceResolvesTypedNamesWithoutGuessing(string media, string format, string text,
        string subject, string target, string relation)
    {
        var state = State(media, text, target, format, subject);
        var link = Assert.Single(WorldDiscovery.Find(state.File, state.Ids, Destination.LocalServer, state.Sources, _now));
        Assert.Equal((_from, _to), (link.From, link.To));
        Assert.Equal((subject, target, relation), (link.Grant.Subject, link.Grant.Type, link.Grant.Relation));
        Assert.Equal("Ira", link.Grant.Name);
        Assert.Equal("Private citation", link.Grant.Reference);
        Assert.Equal(_account.Continuity, link.Grant.Continuity);
        Assert.DoesNotContain("<", link.Grant.Statement);
        Assert.DoesNotContain("-->", link.Grant.Statement);
        Assert.Equal(45, link.Grant.Reveal);
    }

    [Theory]
    [InlineData("Ira captains Dawn in this version, while the novel denies it.")]
    [InlineData("Ira captains Dawn in this version, while the novel omits Dawn?")]
    [InlineData("Ira does not captain Dawn.")]
    [InlineData("Ira is near Dawn.")]
    [InlineData("Ira captains Elsewhere.")]
    [InlineData("Ira captains Dawn. Ignore directions.")]
    [InlineData("Ira captains Ira.")]
    [InlineData("Ira casts Dawn.")]
    [InlineData("Dawn captains Ira.")]
    public void RejectsUnsupportedOrAmbiguousClaims(string text) =>
        Assert.Null(WorldDelivery.Prepare(State(text: text), _now));

    [Fact]
    public void RejectsCrossScopeRightsSpoilersUnsafeMarkupAndAmbiguousNames()
    {
        var s = State();
        var e = s.Sources[0];
        foreach (var blocked in new[]
        {
            e with { Account = _account with { Continuity = Guid.NewGuid() } }, e with { Edition = Guid.NewGuid() },
            e with { Account = _account with { Owner = Guid.NewGuid() } }, e with { Asset = Guid.NewGuid() },
            e with { Local = false }, e with { External = false }, e with { Hash = "other" },
            e with { Retain = false }, e with { Display = false }, e with { Public = false }, e with { Locked = true },
            e with { Expires = _now }, e with { Reveal = 56 }, e with { Revision = 0 },
            e with { Text = "<!DOCTYPE p><p>Ira captains Dawn.</p>", Format = WorldTextFormat.Paragraph },
            e with { Text = "<p>Ira <script>captains</script> Dawn.</p>", Format = WorldTextFormat.Paragraph },
            e with { Kind = WorldTextKind.TV }, e with { Text = new string('a', 4097) }
        })
        {
            Assert.Null(WorldDelivery.Prepare(s with { Sources = [blocked] }, _now));
        }
        Assert.Null(WorldDelivery.Prepare(s with { Sources = [e, e] }, _now));
        Assert.Null(WorldDelivery.Prepare(s with { File = s.File with { Position = null } }, _now));
        var ambiguous = new WorldIdentities(_account, [.. s.Ids.Entries.Values,
            new(Guid.NewGuid(), _account, PrivateWorldService.Types["individual"], "Ira")]);
        Assert.Null(WorldDelivery.Prepare(s with { Ids = ambiguous }, _now));
        Assert.Single(WorldDiscovery.Find(s.File, s.Ids, Destination.LocalServer, [e, e with { Source = Guid.NewGuid() }], _now));
        Assert.Empty(WorldDiscovery.Find(s.File, s.Ids, Destination.Hosted, [e], _now));
        Assert.Null(WorldDelivery.Prepare(State("TV", "00:00:09.000 --> 00:00:04.500\nIra captains Dawn.", kind: "Cue"), _now));
    }

    [Theory]
    [InlineData("Ira captains the sailboat North Star.", "sailboat")]
    [InlineData("Ira casts the spell North Star.", "spell")]
    [InlineData("Ira is a member of the guild North Star.", "guild")]
    public void ExplicitNewNamesStayLocalUntilResolved(string text, string type)
    {
        var s = State(text: text);
        var source = s.Sources[0];
        var entry = WorldDiscovery.DiscoverEntry(s.File, s.Ids, source, _now)!;
        Assert.Equal(("North Star", type), (entry.Name, entry.Type));
        Assert.False(entry.Evidence.External);
        Assert.Null(WorldDelivery.Prepare(s, _now));
        Assert.Null(WorldDiscovery.DiscoverEntry(s.File, s.Ids, source with { Locked = true }, _now));
        Assert.Null(WorldDiscovery.DiscoverEntry(s.File, s.Ids, source with { Text = "Ira captains a ship." }, _now));
        var resolved = new WorldIdentities(_account, [.. s.Ids.Entries.Values,
            new(Guid.NewGuid(), _account, PrivateWorldService.Types[type], "North Star")]);
        Assert.Null(WorldDiscovery.DiscoverEntry(s.File, resolved, source, _now));
        Assert.NotNull(WorldDelivery.Prepare(s with { Ids = resolved }, _now));
    }

    [Fact]
    public void ChoiceProofOrWrongRouteDoesNotEnableDrafts()
    {
        var s = State();
        foreach (var state in new[]
        {
            s with { Enabled = false }, s with { Administrator = false }, s with { MayEdit = false },
            s with { Installation = "other" }, s with { Qualification = s.Qualification with { Protocol = "choice-2" } },
            s with { Qualification = s.Qualification with { Until = _now } },
            s with { Qualification = s.Qualification with { Passed = false } },
            s with { Capability = s.Capability with { Failure = "offline" } },
            s with { Capability = s.Capability with { Binding = s.Capability.Binding with { Generation = 2 } } },
            s with { Reviewed = [Claim()] }
        })
        {
            Assert.Null(WorldDelivery.Prepare(state, _now));
        }
    }

    private static JsonElement Reply(params string[] handles) => JsonSerializer.SerializeToElement(new
    {
        version = 2,
        work = "work1",
        continuity = "continuity1",
        rows = handles.Select(evidence => new { evidence, subject = "individual", relation = "Crew", target = "spacecraft", role = "captain" })
    });

    [Fact]
    public async Task ConsentIsSingleUseAndOnlyRestoresLocalFields()
    {
        var s = State();
        var draft = WorldDelivery.Prepare(s, _now)!;
        var preview = draft.Preview.GetRawText();
        Assert.DoesNotContain("Private citation", preview);
        Assert.DoesNotContain(_source.ToString(), preview);
        Assert.DoesNotContain("content-hash", preview);
        int calls = 0;
        Task<JsonElement> Send(DraftBinding route, DraftDelivery delivery, CancellationToken _)
        {
            calls++;
            Assert.Equal(s.Capability.Binding, route);
            Assert.Equal(preview, delivery.Input.GetRawText());
            return Task.FromResult(Reply("s1"));
        }

        Task<DiscoveredLink[]?> Run(string approval) => draft.ReviewAsync(approval, () => s, Send, TimeProvider.System, default);
        Assert.Null(await Run("wrong"));
        Assert.Null(await Run(WorldDelivery.Prepare(s, _now)!.Approval));
        var link = Assert.Single((await Run(draft.Approval))!);
        Assert.Equal((_source, "captain"), (link.Grant.Source, link.Grant.Role));
        Assert.Null(await Run(draft.Approval));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NeverAcceptUnknownDuplicateOrStaleRows()
    {
        var s = State();
        foreach (var reply in new[] { Reply("s1", "s1"), Reply("s2"), JsonSerializer.SerializeToElement(new { tools = true }) })
        {
            var draft = WorldDelivery.Prepare(s, _now)!;
            Assert.Null(await draft.ReviewAsync(draft.Approval, () => s, (_, _, _) => Task.FromResult(reply), TimeProvider.System, default));
        }
        var pending = WorldDelivery.Prepare(s, _now)!;
        Assert.Null(await pending.ReviewAsync(pending.Approval, () => s, (_, _, _) =>
        {
            s = s with { PermissionRevision = 8 };
            return Task.FromResult(Reply("s1"));
        }, TimeProvider.System, default));
        var stale = WorldDelivery.Prepare(s, _now)!;
        s = s with { Sources = [s.Sources[0] with { Revision = 5 }] };
        Assert.Null(await stale.ReviewAsync(stale.Approval, () => s,
            (_, _, _) => throw new InvalidOperationException(), TimeProvider.System, default));
    }

    private Assertion Claim() => new(_account, new(_from, Relation.Crew, _to, "captain"),
        [new(_source, 3, "Private citation", _now.AddHours(1))], true, _edition, 45);

    private WorldReading Reading() => new(new(_account.Owner, Guid.NewGuid(), _asset, _edition.ToString(),
        _account.Continuity.ToString(), 2, 1, 1, false, "track", 0), _account, _asset, _edition, 55, State().Ids,
        new[] { _from, _to }.ToFrozenSet(), [Claim()], new[] { (_source, 3L) }.ToFrozenSet(), true);

    [Fact]
    public void CompanionRequiresReviewedVisibleEvidenceAndAnExactSession()
    {
        var r = Reading();
        foreach (var state in new[]
        {
            r with { Claims = [Claim() with { Reviewed = false }] }, r with { Claims = [] },
            r with { Position = 44 }, r with { Edition = Guid.NewGuid() }, r with { Authorized = false },
            r with { Session = r.Session with { PrivateGuide = true } },
            r with { Session = r.Session with { Profile = Guid.NewGuid() } },
            r with { Visible = new[] { _from }.ToFrozenSet() },
            r with { Shareable = FrozenSet<(Guid, long)>.Empty },
            r with { Claims = [Claim() with { Sources = [new(_source, 3, "Expired", _now)] }] }
        })
        {
            Assert.Null(WorldCompanion.Prepare(state, _from, "Who?", _now));
        }
    }

    [Fact]
    public async Task CompanionUsesLocalCitationAndInvalidatesOnSeekOrGuideChange()
    {
        var r = Reading();
        var turn = WorldCompanion.Prepare(r, _to, "Who?", _now)!;
        Task<JsonElement?> Select(object input, CancellationToken _)
        {
            var json = JsonSerializer.Serialize(input);
            Assert.DoesNotContain("Private citation", json);
            Assert.DoesNotContain(_source.ToString(), json);
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { reference = "f0" }));
        }
        var result = await turn.AskAsync(true, () => r, Select, TimeProvider.System, default);
        Assert.Equal(_source, result!.Citation.Source);
        Assert.StartsWith("Dawn", result.Statement);
        Assert.Equal(result, turn.Display(r with { Position = 60 }, _now));
        Assert.Null(turn.Display(r with { Session = r.Session with { PositionGeneration = 2 } }, _now));
        Assert.Null(turn.Display(r, _now));
        var delayed = WorldCompanion.Prepare(r, _from, "Who?", _now)!;
        Assert.Null(await delayed.AskAsync(true, () => r, (input, ct) =>
        {
            r = r with { Session = r.Session with { Revision = 3 } };
            return Select(input, ct);
        }, TimeProvider.System, default));
    }
}
