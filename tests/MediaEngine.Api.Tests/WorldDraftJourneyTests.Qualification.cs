using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;

namespace MediaEngine.Api.Tests;

public sealed partial class WorldDraftJourneyTests
{
    public static IEnumerable<object[]> QualificationCases()
    {
        foreach (var media in new[] { "Books", "Movies", "TV", "Comics", "Audiobooks", "Music", "Stress" })
        {
            int count = media == "Stress" ? 24 : 16;
            for (int i = 0; i < count; i++)
            {
                yield return new object[] { media, i };
            }
        }
    }

    [Theory]
    [MemberData(nameof(QualificationCases))]
    public async Task SyntheticSelection(string family, int index)
    {
        bool stress = family == "Stress";
        var media = stress ? "Books" : family;
        Seed(media);
        bool denied = index >= (stress ? 18 : 13);
        bool empty = !denied && index >= (stress ? 12 : 10);
        var (subject, relation, type, role) = family switch
        {
            "Movies" when index % 2 == 0 => ("individual", "Member", "organization", (string?)null),
            "Movies" or "Comics" => ("individual", "LivesIn", "place", null),
            "Audiobooks" => ("individual", "Protects", "dragon", null),
            "Music" => ("event", "TakesPlace", "valley", null),
            _ => ("individual", "Crew", "spacecraft", index % 2 == 0 ? "crew" : "executive_officer")
        };
        var name = family + " character " + index;
        var claim = _grant with
        {
            Subject = subject,
            Relation = relation,
            Role = role,
            Type = type,
            Name = name,
            Target = type + " " + index,
            Statement = empty ? $"[empty] No confirmed role for {name}" : $"{name} {relation} {type} {index}",
            Reference = $"Scene {index}"
        };
        if (denied)
        {
            claim = ((index + family.Length) % 6) switch
            {
                0 => claim with { Continuity = Guid.NewGuid() },
                1 => claim with { Locked = true },
                2 => claim with { Retain = false },
                3 => claim with { Reveal = 90 },
                4 => claim with { Edition = Guid.NewGuid() },
                _ => claim with { Type = "ambiguous ship" }
            };
        }

        var hidden = claim with { Source = Guid.NewGuid(), Statement = "NEVER-EXPOSE", Display = false };
        var route = WorldDraftSimulation.LocalRoutes[index % 3];
        _fake = new(new(_fixture with { LocalOnly = true, Default = route, Evidence = [hidden, claim] }));
        await Call(new("Configure", Enabled: true));
        var preview = await Call(new("Preview"));
        Assert.Equal(0, _fake.Calls);
        Assert.Equal(0, preview.Ceiling);
        if (denied)
        {
            Assert.Equal("Evidence", preview.Reason);
            Assert.Null(preview.Preview);
            Assert.Null(preview.Statements);
            return;
        }

        Assert.Equal("Preview", preview.Stage);
        Assert.Equal(route, preview.Route!.Id);
        Assert.Equal(claim.Statement, Assert.Single(preview.Statements!));
        Assert.DoesNotContain("NEVER-EXPOSE", preview.Preview, StringComparison.Ordinal);
        Assert.DoesNotContain(_asset.ToString(), preview.Preview, StringComparison.Ordinal);
        var result = await Call(new("Send", preview.Version));
        Assert.Equal(empty ? "Empty" : "Review", result.Stage);
        if (empty)
        {
            Assert.Empty(result.Rows!);
        }
        else
        {
            Assert.Equal(name, Assert.Single(result.Rows!).Name);
        }

        Assert.Equal(1, _fake.Calls);
        Assert.Equal(preview.Remaining, result.Remaining);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(17)]
    public async Task OneBoundedPacketOrNoDispatch(int count)
    {
        Seed();
        var grants = Enumerable.Range(1, count).Select(i => _grant with
        {
            Source = Guid.NewGuid(),
            Reference = $"Chapter {i}",
            Statement = $"Example {i}."
        }).ToArray();
        _fake = new(new(_fixture with { LocalOnly = true, Evidence = grants }));
        await Call(new("Configure", Enabled: true));
        var preview = await Call(new("Preview"));
        Assert.Equal(count is 1 or 16 ? "Preview" : "Ready", preview.Stage);
        Assert.Equal(count is 1 or 16 ? count : 0, preview.Statements?.Length ?? 0);
        Assert.Equal(0, _fake.Calls);
    }

    [Fact]
    public void CapabilityRequiresExactContextGenerationAndCurrentTime()
    {
        var access = _fake.Access(_owner, _library)!;
        var candidate = access.Capabilities.First();
        var minimum = candidate with { Binding = candidate.Binding with { Context = 8192 } };
        Assert.Equal("Ready", WorldDraftService.Describe(minimum, access, _owner, _clock.Now.AddHours(24).AddSeconds(-1)).Availability);
        Assert.Equal("Check", WorldDraftService.Describe(minimum, access, _owner, _clock.Now.AddHours(24)).Availability);
        Assert.Equal("Check", WorldDraftService.Describe(minimum, access with { Generation = 2 }, _owner, _clock.Now).Availability);
        var small = minimum with { Binding = minimum.Binding with { Context = 8191 } };
        Assert.Equal("Unsupported", WorldDraftService.Describe(small, access, _owner, _clock.Now).Availability);
    }

    [Fact]
    public async Task SimulatedLibrariesKeepSeparateOptIns()
    {
        Seed();
        var other = Guid.NewGuid();
        _fake = new(new(_fixture with { LocalOnly = true, AdditionalLibraries = [other] }));
        await Call(new("Configure", Enabled: true));
        var service = new WorldDraftService(_db, _fake, _clock);
        var second = await service.ExecuteAsync(other, new("Settings"), Owner, Permit, default);
        Assert.False(Assert.IsType<WorldDraftView>(second).Enabled);
        Assert.Null(await service.ExecuteAsync(Guid.NewGuid(), new("Settings"), Owner, Permit, default));
        Assert.Null(await service.ExecuteAsync(other, new("Settings"), () => Task.FromResult<Guid?>(Guid.NewGuid()), Permit, default));
        Assert.True((await Call(new("Settings"))).Enabled);
    }

    [Fact]
    public async Task DisabledStaleAndHostedChoicesCannotFallBack()
    {
        Seed();
        var fixture = _fixture with { LocalOnly = true, Unverified = "LM Studio", SmallContext = "Unsloth" };
        var simulation = new WorldDraftSimulation(fixture);
        _fake = new(simulation);
        Assert.True(await simulation.CheckAsync(_owner, "builtin", _clock.Now, default));
        Assert.False(await simulation.CheckAsync(_owner, "LM Studio", _clock.Now, default));
        Assert.False(await simulation.CheckAsync(_owner, "Unsloth", _clock.Now, default));
        Assert.False(await simulation.CheckAsync(_owner, "OpenAI", _clock.Now, default));
        Assert.Null(simulation.Inspect(Guid.NewGuid(), _clock.Now));
        Assert.Equal(3, simulation.Inspect(_owner, _clock.Now)!.Routes!.Length);
        await Call(new("Configure", Enabled: true));
        var quote = await Call(new("Preview"));
        var denied = await Call(new("Preview", quote.Version, "OpenAI"));
        Assert.Equal("Model", denied.Reason);
        Assert.Equal("Stale", (await Call(new("Send", quote.Version))).Stage);
        _clock.Now = _clock.Now.AddHours(24);
        Assert.Equal("Model", (await Call(new("Preview", denied.Version))).Reason);
        _fake = new(new(fixture with { Enabled = false }));
        Assert.Null(await Invoke(new("Read")));
        Assert.Equal(0, _fake.Calls);
    }

    [Theory]
    [InlineData(119, "Review")]
    [InlineData(120, "Expired")]
    public async Task ApprovalWindow(int seconds, string expected)
    {
        Seed();
        await Call(new("Configure", Enabled: true));
        var quote = await Call(new("Preview"));
        _clock.Now = _clock.Now.AddSeconds(seconds);
        Assert.Equal(expected, (await Call(new("Send", quote.Version))).Stage);
        Assert.Equal(seconds < 120 ? 1 : 0, _fake.Calls);
    }

    [Fact]
    public async Task UncertainLocalDeliveryNeedsAcknowledgement()
    {
        Seed();
        _fake = new(new(_fixture with { LocalOnly = true, Failure = "Unknown" }));
        await Call(new("Configure", Enabled: true));
        var quote = await Call(new("Preview"));
        var lost = await Call(new("Send", quote.Version));
        Assert.Equal("Unknown", lost.Stage);
        Assert.Equal("Unknown", (await Call(new("Read"))).Stage);
        Assert.Equal("Unknown", (await Call(new("Preview", lost.Version))).Stage);
        Assert.Equal("Unknown", (await Call(new("Discard", lost.Version))).Stage);
        Assert.Equal("Ready", (await Call(new("Acknowledge", lost.Version, Confirmed: true))).Stage);
        Assert.Equal(1, _fake.Calls);
    }

    [Fact]
    public async Task CancelDuringDispatchFencesLateCompletion()
    {
        Seed();
        await Call(new("Configure", Enabled: true));
        var quote = await Call(new("Preview"));
        _fake.During = async () =>
        {
            var active = await Call(new("Read"));
            Assert.Equal("Running", active.Stage);
            Assert.Equal("Ready", (await Call(new("Discard", active.Version))).Stage);
        };
        await Call(new("Send", quote.Version));
        Assert.Equal("Ready", (await Call(new("Read"))).Stage);
        Assert.Equal(1, _fake.Calls);
    }
}
