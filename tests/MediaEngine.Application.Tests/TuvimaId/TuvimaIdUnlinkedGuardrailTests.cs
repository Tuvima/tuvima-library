using System.Text.RegularExpressions;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Spec tuvima-id-sign-in acceptance A1 and the contract's ground rule 3: an unlinked server makes no network call to Tuvima. Every request goes
/// through one message handler that counts and refuses, so a single stray call fails these tests.
/// </summary>
public sealed class TuvimaIdUnlinkedGuardrailTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NothingLeaves_WhileTheServerIsUnlinked_NoMatterWhatIsAsked(bool featureConfigured)
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy, enabled: featureConfigured);

        var status = await world.Links.GetStatusAsync();
        var poll = await world.Links.PollLinkAsync();
        var unlink = await world.Links.UnlinkAsync();
        var rotation = await world.Links.RotateKeyAsync();
        await world.Links.TreatAsUnlinkedAsync();
        var calls = new[]
        {
            await world.ServerClient.GetAsync("me"),
            await world.ServerClient.PostAsync("me/keys", new { }),
            await world.ServerClient.PatchAsync("me", new { name = "x" }),
            await world.ServerClient.PutAsync("me/people/abc", new { name = "x" }),
            await world.ServerClient.DeleteAsync("me"),
        };

        Assert.Equal(0, spy.Count);
        Assert.Equal(featureConfigured ? TuvimaIdLinkStates.NotLinked : TuvimaIdLinkStates.ComingSoon, status.State);
        Assert.Equal(featureConfigured ? TuvimaIdPollOutcomes.NotStarted : TuvimaIdPollOutcomes.ComingSoon, poll.Outcome);
        Assert.Equal(TuvimaIdUnlinkOutcomes.NotLinked, unlink.Outcome);
        Assert.Equal(featureConfigured ? TuvimaIdKeyRotationOutcome.NotLinked : TuvimaIdKeyRotationOutcome.ComingSoon, rotation);
        Assert.All(calls, call => Assert.Equal(featureConfigured ? TuvimaIdCallOutcome.NotLinked : TuvimaIdCallOutcome.ComingSoon, call.Outcome));
    }

    [Fact]
    public async Task WithNoAddressConfigured_EvenStartingToLinkSendsNothing_AndSaysComingSoon()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy, enabled: false);

        var started = await world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        Assert.Equal(TuvimaIdStartOutcomes.ComingSoon, started.Outcome);
        Assert.Equal(0, spy.Count);
        Assert.Null(await world.Repository.GetAsync());
        Assert.Equal(TuvimaIdKeyState.Missing, await world.Keys.GetStateAsync());
    }

    [Fact]
    public async Task AfterLinkingWasStartedButNeverApproved_AndThenAbandoned_NothingMoreIsSent()
    {
        using var world = new TuvimaIdWorld();
        await world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);
        await world.Links.UnlinkAsync();
        var before = world.Fake.Requests.Count;

        await world.Links.GetStatusAsync();
        await world.Links.PollLinkAsync();
        await world.ServerClient.GetAsync("me");

        Assert.Equal(before, world.Fake.Requests.Count);
    }

    [Fact]
    public void BuildingTheServices_SendsNothing_AndOnlyTheOwnersLinkActionsCanStartACall()
    {
        var spy = new SpyHandler();

        using var world = new TuvimaIdWorld(spy);

        Assert.Equal(0, spy.Count);

        // The one background loop (ID-WP5) lives in its own file and nothing else in the folder may start work on its own. It is a loop over
        // RunDueWorkAsync, which makes no call while the server is unlinked (see the tests above and TuvimaIdSyncScheduleTests).
        var files = SourceTree.CsFiles(SourceTree.Src("MediaEngine.Application", "TuvimaId")).ToList();
        var others = files.Where(file => !file.FullPath.EndsWith("TuvimaIdSyncHostedService.cs", StringComparison.Ordinal));
        var source = string.Join("\n", others.Select(file => SourceTree.WithoutCommentsAndQuotedText(File.ReadAllText(file.FullPath))));
        Assert.False(
            Regex.IsMatch(source, @"\b(IHostedService|BackgroundService|ExecuteAsync|IHostedLifecycleService|PeriodicTimer|System\.Threading\.Timer)\b"),
            "Only TuvimaIdSyncHostedService starts background work in the Tuvima ID code: nothing is sent unless an administrator acts or that loop finds the server linked.");

        var loop = SourceTree.WithoutCommentsAndQuotedText(File.ReadAllText(files.Single(file => file.FullPath.EndsWith("TuvimaIdSyncHostedService.cs", StringComparison.Ordinal)).FullPath));
        Assert.Contains("RunDueWorkAsync", loop, StringComparison.Ordinal);
        Assert.DoesNotContain("HttpClient", loop, StringComparison.Ordinal);
        Assert.DoesNotContain("IHttpClientFactory", loop, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSyncDoesNothing_WhileUnlinked_EvenWhenATuvimaIdSignInIsAnnounced()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy);

        var beforeLinking = await world.Sync.RunDueWorkAsync();
        world.Sync.RequestChangesCheck();
        var afterRequest = await world.Sync.RunDueWorkAsync();
        var plan = await world.Plan.GetAsync();

        Assert.False(beforeLinking.Linked || afterRequest.Linked);
        Assert.Equal(TuvimaIdPlanState.NotLinked, plan.State);
        Assert.Equal(0, spy.Count);
    }

    [Fact]
    public void TheTuvimaIdWireTypes_CarryNoKeyTokenOrTuvimaAddress()
    {
        var properties = typeof(TuvimaIdStatusResponse).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(TuvimaIdStatusResponse).Namespace)
            .SelectMany(type => type.GetProperties())
            .Select(property => property.Name)
            .ToList();

        Assert.DoesNotContain(properties, name => Regex.IsMatch(name, "Hostname|Address|Token|Secret|Private|Jwk|PublicKey|Thumbprint|ClientId|ServerId|Installation", RegexOptions.IgnoreCase));
    }
}
