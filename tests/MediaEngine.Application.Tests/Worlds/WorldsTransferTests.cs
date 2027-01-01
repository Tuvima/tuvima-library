using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.Worlds;
using WorldsFixture;

namespace MediaEngine.Application.Tests.Worlds;

public sealed class WorldsTransferTests
{
    private static readonly WorldsLookup Print = new("book", "demo-print:1");
    private static readonly DateOnly Date = new(2026, 12, 30);
    private readonly Clock _clock = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly Fixture _fixture;

    public WorldsTransferTests()
    {
        _fixture = new(_clock, _key);
        _fixture.Seed();
    }

    private Guid Start() => Assert.IsType<Fixture.Offer>(_fixture.Begin(Fixture.Persona, Print, Date)).Nonce;

    [Fact]
    public void ProofBindsEveryConfirmedFieldToOneSocialTicket()
    {
        var offer = Assert.IsType<Fixture.Offer>(_fixture.Begin(Fixture.Persona, Print, Date));
        Assert.Equal($$"""{"nonce":"{{offer.Nonce}}","medium":"book","reference":"demo-print:1","date":"2026-12-30"}""",
            JsonSerializer.Serialize(offer, JsonSerializerOptions.Web));
        var ticket = Guid.NewGuid();
        var input = $"worlds.private.v1|{Fixture.Persona}|{ticket}|{offer.Nonce}|book|demo-print:1|2026-12-30";
        Assert.Equal(Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(input))),
            _fixture.Approve(offer.Nonce, Fixture.Persona, ticket));
        Assert.Null(_fixture.Approve(offer.Nonce, Fixture.Persona, ticket));
    }

    [Theory]
    [InlineData("Child")]
    [InlineData("Shared")]
    [InlineData("Guest")]
    [InlineData("Signed out")]
    public void SwitchingInvalidatesOldConsentEvenAfterReturning(string profile)
    {
        var session = _fixture.Session;
        var nonce = Start();
        Assert.True(_fixture.Switch(profile));
        Assert.NotEqual(session, _fixture.Session);
        foreach (var copy in _fixture.Open(new("book", "demo-work:1")))
        {
            Assert.Null(_fixture.Begin(Fixture.Persona, new("book", copy.Reference), Date));
        }
        Assert.True(_fixture.Switch("Adult"));
        Assert.Null(_fixture.Approve(nonce, Fixture.Persona, Guid.NewGuid()));
    }

    [Fact]
    public void CancellationExpiryWrongRecipientAndReplacementFailClosed()
    {
        var first = Start();
        var second = Start();
        Assert.Null(_fixture.Approve(first, Fixture.Persona, Guid.NewGuid()));
        Assert.True(_fixture.Cancel(second));
        Assert.Null(_fixture.Approve(second, Fixture.Persona, Guid.NewGuid()));
        var expired = Start();
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(_fixture.Approve(expired, Fixture.Persona, Guid.NewGuid()));
        Assert.Null(_fixture.Begin(Guid.NewGuid(), Print, Date));
        var wrong = Start();
        Assert.Null(_fixture.Approve(wrong, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Null(_fixture.Approve(wrong, Fixture.Persona, Guid.NewGuid()));
    }

    [Fact]
    public void LocalOnlyChoicesRemainScopedAndRequireExactEditionForTransfer()
    {
        var film = new WorldsLookup("film", "demo-work:3");
        Assert.Equal(2, _fixture.Open(film).Length);
        Assert.Null(_fixture.Begin(Fixture.Persona, film, Date));
        Assert.Empty(_fixture.Open(new("film", "demo-work:2")));
        Assert.Empty(_fixture.Open(new("book", "demo-ebook:1")));
        Assert.NotNull(_fixture.Begin(Fixture.Persona, new("film", "demo-cut:2"), Date));
        _fixture.Switch("Child");
        Assert.Empty(_fixture.Open(film));
        Assert.Equal("demo-ebook:1", Assert.Single(_fixture.Open(new("book", "demo-work:1"))).Reference);
    }

    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }
}
