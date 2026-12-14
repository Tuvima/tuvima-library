using System.Security.Cryptography;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Storage;
using MediaEngine.Storage.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>A message handler that counts every request and never lets one through: the proof that nothing leaves while unlinked.</summary>
internal sealed class SpyHandler : HttpMessageHandler
{
    public int Count { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Count++;
        throw new InvalidOperationException($"An outbound request left the Engine: {request.Method} {request.RequestUri?.AbsolutePath}");
    }
}

/// <summary>Passes requests to the fake, but a test can answer or break one first.</summary>
internal sealed class InterceptingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    public Func<HttpRequestMessage, HttpResponseMessage?>? Intercept { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Intercept?.Invoke(request) is { } answer ? Task.FromResult(answer) : base.SendAsync(request, cancellationToken);
}

/// <summary>The server's own home-network origins, set by the test.</summary>
internal sealed class TestReturnAddressSource : ITuvimaIdReturnAddressSource
{
    public List<string> Origins { get; } = [];

    public IReadOnlyList<string> GetOrigins() => Origins.ToArray();
}

/// <summary>
/// Everything the Tuvima ID code needs, built the way the Engine builds it but over a real temporary data store and keys folder and a fake
/// Tuvima ID: the services, the clock, and the config file that switches the feature on.
/// </summary>
internal sealed class TuvimaIdWorld : IDisposable
{
    public const string ServerName = "Test Library";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-id-{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly HandlerHttpClientFactory _factory;

    public TuvimaIdWorld(HttpMessageHandler? handler = null, bool enabled = true)
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();

        ConfigDirectory = Path.Combine(_root, "config");
        Directory.CreateDirectory(ConfigDirectory);
        Clock = new ManualTestClock(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        Fake = new FakeTuvimaId(Clock);
        Network = new InterceptingHandler(handler ?? Fake);
        var factory = new HandlerHttpClientFactory(Network);

        RootKey = RandomNumberGenerator.GetBytes(32);
        Secrets = new ConfigFolderSecretsStore(ConfigDirectory, new FixedSecretsRootKey(RootKey));
        Repository = new TuvimaIdLinkRepository(_database);
        Keys = new TuvimaIdServerKeys(Secrets);
        Configuration = new TuvimaIdConfigurationProvider(() => ConfigDirectory);
        Store = new TuvimaIdLocalLink(Repository, Keys, Clock, NullLogger<TuvimaIdLocalLink>.Instance);
        _factory = factory;
        Discovery = new TuvimaIdDiscovery(factory, Configuration, Clock, NullLogger<TuvimaIdDiscovery>.Instance);
        ServerClientImpl = RestartedClient();
        AddressSource = new TestReturnAddressSource();
        AddressSource.Origins.Add(HomeOrigin);
        ReturnAddresses = new TuvimaIdReturnAddressService(AddressSource, ServerClientImpl, Store, NullLogger<TuvimaIdReturnAddressService>.Instance);
        SyncRepository = new TuvimaIdSyncRepository(_database);
        People = new TuvimaIdPeopleRepository(_database);
        KeySource = new TuvimaIdPlanProofKeySource(factory, Discovery, SyncRepository, Clock, NullLogger<TuvimaIdPlanProofKeySource>.Instance);
        Plan = new TuvimaIdPlanService(Configuration, Repository, SyncRepository, People, Clock);
        Sync = new TuvimaIdSyncService(Configuration, Store, ServerClientImpl, SyncRepository, Repository, People, KeySource, Clock, NullLogger<TuvimaIdSyncService>.Instance);
        Links = new TuvimaIdLinkService(
            factory, Configuration, Discovery, Store, Keys, Repository, ServerClientImpl, ReturnAddresses, new TuvimaIdLinkOptions("1.0.0"), Clock, NullLogger<TuvimaIdLinkService>.Instance);
        SignIn = new TuvimaIdSignInService(
            factory, Configuration, Discovery, Store, ServerClientImpl, ReturnAddresses, Clock, NullLogger<TuvimaIdSignInService>.Instance);

        if (enabled)
        {
            Enable();
        }
    }

    /// <summary>The origin the test browser uses to reach this server.</summary>
    public const string HomeOrigin = "http://library.local:5016";

    public TestReturnAddressSource AddressSource { get; }

    public TuvimaIdReturnAddressService ReturnAddresses { get; }

    public TuvimaIdSignInService SignIn { get; }

    /// <summary>The temporary folder holding the data store, the keys and the config of this world.</summary>
    public string Root => _root;

    public string ConfigDirectory { get; }

    public ManualTestClock Clock { get; }

    public FakeTuvimaId Fake { get; }

    public InterceptingHandler Network { get; }

    public byte[] RootKey { get; }

    public ConfigFolderSecretsStore Secrets { get; }

    public TuvimaIdLinkRepository Repository { get; }

    public TuvimaIdServerKeys Keys { get; }

    public TuvimaIdConfigurationProvider Configuration { get; }

    public TuvimaIdLocalLink Store { get; }

    public TuvimaIdDiscovery Discovery { get; }

    /// <summary>A server client with nothing remembered, as after the Engine restarted: it holds no token and no cached answer.</summary>
    public TuvimaIdServerClient RestartedClient() =>
        new(_factory, Configuration, Discovery, Store, Clock, NullLogger<TuvimaIdServerClient>.Instance);

    public TuvimaIdServerClient ServerClientImpl { get; }

    public ITuvimaIdServerClient ServerClient => ServerClientImpl;

    public TuvimaIdLinkService Links { get; }

    public DatabaseConnection Database => _database;

    public TuvimaIdSyncRepository SyncRepository { get; }

    public TuvimaIdPeopleRepository People { get; }

    public TuvimaIdPlanProofKeySource KeySource { get; }

    public TuvimaIdPlanService Plan { get; }

    public TuvimaIdSyncService Sync { get; }

    /// <summary>A sync service with nothing remembered, as after the Engine restarted: every look is "the first look" again.</summary>
    public TuvimaIdSyncService RestartedSync() =>
        new(Configuration, Store, RestartedClient(), SyncRepository, Repository, People, KeySource, Clock, NullLogger<TuvimaIdSyncService>.Instance);

    /// <summary>The client id Tuvima ID gave this server when it was linked.</summary>
    public async Task<string> ClientIdAsync() => (await Repository.GetAsync())!.ClientId!;

    /// <summary>Links with real signed plan proofs from the fake, and runs one pass so the first proof is fetched and checked, as the Engine does just after linking.</summary>
    public async Task LinkWithSignedProofsAsync(Action<FakeTuvimaId>? configure = null)
    {
        Fake.SignedPlanProofs = true;
        configure?.Invoke(Fake);
        var linked = await LinkAsync();
        Assert.Equal(Contracts.TuvimaId.TuvimaIdPollOutcomes.Linked, linked.Outcome);
        await Sync.RunDueWorkAsync();
    }

    public void Enable() =>
        File.WriteAllText(
            Path.Combine(ConfigDirectory, "tuvima-id.json"),
            $$"""{ "issuer_url": "{{FakeTuvimaId.Issuer.AbsoluteUri}}", "client_id": "{{FakeTuvimaId.AppClientId}}", "show_owner_name": true }""");

    /// <summary>Starts linking, has the owner approve, polls once more and returns the finishing answer.</summary>
    public async Task<Contracts.TuvimaId.TuvimaIdLinkPollResponse> LinkAsync()
    {
        var started = await Links.StartLinkAsync(ServerName);
        Assert.Equal(Contracts.TuvimaId.TuvimaIdStartOutcomes.Started, started.Outcome);
        Fake.ApproveDevice();
        Clock.Advance(TimeSpan.FromSeconds(6));
        return await Links.PollLinkAsync();
    }

    public async Task<string> LocalKeyThumbprintAsync()
    {
        using var key = await Keys.LoadAsync();
        Assert.NotNull(key);
        return TuvimaIdJose.Thumbprint(key);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDirectory(_root);
    }
}
