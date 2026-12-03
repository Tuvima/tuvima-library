using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Application.Backups;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Application.Tests;

public sealed class CloudBackupSealerTests
{
    private const string Passphrase = "correct horse battery staple";
    private const int HeaderLength = 96;

    private readonly CloudBackupSealer _sealer = new();

    private static byte[] SampleBackup() => Encoding.UTF8.GetBytes("a backup archive: settings, progress, corrections " + new string('x', 3000));

    private byte[] Seal(byte[] plain, string passphrase = Passphrase) => _sealer.Seal(new MemoryStream(plain), passphrase);

    private CloudBackupOpenResult Open(byte[] sealedBytes, string passphrase = Passphrase) => _sealer.Open(new MemoryStream(sealedBytes), passphrase);

    private static byte[] Flip(byte[] bytes, int index)
    {
        var copy = (byte[])bytes.Clone();
        copy[index] ^= 0x01;
        return copy;
    }

    [Fact]
    public void Passphrase_IsUsedExactlyAsTyped_NotTrimmed()
    {
        var sealedBytes = _sealer.Seal(new MemoryStream(SampleBackup()), "hunter2hunter2 ");

        var withoutSpace = _sealer.Open(new MemoryStream(sealedBytes), "hunter2hunter2");
        var withSpace = _sealer.Open(new MemoryStream(sealedBytes), "hunter2hunter2 ");

        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, withoutSpace.Status);
        Assert.Equal(CloudBackupOpenStatus.Opened, withSpace.Status);
        Assert.True(CloudBackupPassphraseStrength.MeetsMinimum("1234567 "));
    }

    [Fact]
    public void Open_WithAPassphraseThatCannotBeNormalised_FailsCleanlyInsteadOfThrowing()
    {
        var sealedBytes = _sealer.Seal(new MemoryStream(SampleBackup()), "a good passphrase here");

        var result = _sealer.Open(new MemoryStream(sealedBytes), "bad\ud800passphrase");

        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, result.Status);
    }

    [Fact]
    public void SealedBackup_OpensWithTheSamePassphrase_AndGivesBackTheSameBytes()
    {
        var plain = SampleBackup();

        var result = Open(Seal(plain));

        Assert.Equal(CloudBackupOpenStatus.Opened, result.Status);
        Assert.Equal(plain, result.Plain);
    }

    [Fact]
    public void SealedBackup_HoldsNoReadablePlaintext_AndStartsWithTheMagic()
    {
        var plain = SampleBackup();

        var sealedBytes = Seal(plain);

        Assert.Equal("TUVSEAL1", Encoding.ASCII.GetString(sealedBytes, 0, 8));
        Assert.Equal(HeaderLength + plain.Length + 16, sealedBytes.Length);
        Assert.DoesNotContain("a backup archive", Encoding.UTF8.GetString(sealedBytes));
    }

    [Fact]
    public void EmptyBackup_SealsAndOpens()
    {
        var result = Open(Seal([]));

        Assert.Equal(CloudBackupOpenStatus.Opened, result.Status);
        Assert.Empty(result.Plain!);
    }

    [Fact]
    public void WrongPassphrase_IsRefusedCleanly_WithNoPlaintext()
    {
        var sealedBytes = Seal(SampleBackup());

        var result = Open(sealedBytes, "not the right passphrase");

        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, result.Status);
        Assert.Null(result.Plain);
    }

    [Fact]
    public void WrongPassphrase_CanBeRetried_AndTheRightOneThenOpens()
    {
        var plain = SampleBackup();
        var sealedBytes = Seal(plain);

        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, Open(sealedBytes, "wrong wrong wrong").Status);
        var result = Open(sealedBytes);

        Assert.Equal(CloudBackupOpenStatus.Opened, result.Status);
        Assert.Equal(plain, result.Plain);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingPassphrase_IsRefusedAsWrongPassphrase_NotAnException(string passphrase)
    {
        var result = Open(Seal(SampleBackup()), passphrase);

        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, result.Status);
        Assert.Null(result.Plain);
    }

    [Fact]
    public void PassphraseCase_Matters()
    {
        var result = Open(Seal(SampleBackup()), Passphrase.ToUpperInvariant());

        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, result.Status);
    }

    [Fact]
    public void PassphraseInDifferentUnicodeForms_OpensTheSameBackup()
    {
        var composed = "café au lait 2026";
        var decomposed = "café au lait 2026";

        var result = Open(Seal(SampleBackup(), composed), decomposed);

        Assert.Equal(CloudBackupOpenStatus.Opened, result.Status);
    }

    [Fact]
    public void TwoSealsOfTheSameBackup_Differ_ButBothOpen()
    {
        var plain = SampleBackup();

        var first = Seal(plain);
        var second = Seal(plain);

        Assert.NotEqual(first, second);
        Assert.NotEqual(first.AsSpan(16, 32).ToArray(), second.AsSpan(16, 32).ToArray());
        Assert.NotEqual(first.AsSpan(48, 12).ToArray(), second.AsSpan(48, 12).ToArray());
        Assert.Equal(plain, Open(first).Plain);
        Assert.Equal(plain, Open(second).Plain);
    }

    [Theory]
    [InlineData(0, "magic first byte")]
    [InlineData(7, "magic last byte")]
    [InlineData(10, "kdf id")]
    [InlineData(11, "reserved byte")]
    [InlineData(12, "iterations high byte")]
    [InlineData(15, "iterations low byte")]
    [InlineData(16, "salt first byte")]
    [InlineData(47, "salt last byte")]
    [InlineData(48, "nonce first byte")]
    [InlineData(59, "nonce last byte")]
    [InlineData(64, "key check first byte")]
    [InlineData(95, "key check last byte")]
    public void AlteredHeader_IsRefused_WithNoPlaintext(int index, string region)
    {
        var tampered = Flip(Seal(SampleBackup()), index);

        var result = Open(tampered);

        Assert.True(result.Status != CloudBackupOpenStatus.Opened, $"A change to the {region} was accepted.");
        Assert.Null(result.Plain);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public void AlteredVersion_IsRefusedAsUnsupportedVersion(int index)
    {
        var result = Open(Flip(Seal(SampleBackup()), index));

        Assert.Equal(CloudBackupOpenStatus.UnsupportedVersion, result.Status);
        Assert.Null(result.Plain);
    }

    [Fact]
    public void AnotherFormatVersion_IsRefusedAsUnsupportedVersion()
    {
        var sealedBytes = Seal(SampleBackup());
        BinaryPrimitives.WriteUInt16BigEndian(sealedBytes.AsSpan(8, 2), 2);

        var result = Open(sealedBytes);

        Assert.Equal(CloudBackupOpenStatus.UnsupportedVersion, result.Status);
        Assert.Null(result.Plain);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    [InlineData(62)]
    [InlineData(63)]
    public void AlteredLength_IsRefused(int index)
    {
        var tampered = Flip(Seal(SampleBackup()), index);

        var result = Open(tampered);

        Assert.True(result.Status != CloudBackupOpenStatus.Opened);
        Assert.Null(result.Plain);
    }

    [Fact]
    public void AlteredCiphertext_IsRefusedAsDamaged_WhenThePassphraseIsRight()
    {
        var sealedBytes = Seal(SampleBackup());

        foreach (var index in new[] { HeaderLength, HeaderLength + 1500, sealedBytes.Length - 17 })
        {
            var result = Open(Flip(sealedBytes, index));

            Assert.Equal(CloudBackupOpenStatus.Damaged, result.Status);
            Assert.Null(result.Plain);
        }
    }

    [Fact]
    public void AlteredTag_IsRefusedAsDamaged()
    {
        var sealedBytes = Seal(SampleBackup());

        foreach (var index in new[] { sealedBytes.Length - 16, sealedBytes.Length - 1 })
        {
            var result = Open(Flip(sealedBytes, index));

            Assert.Equal(CloudBackupOpenStatus.Damaged, result.Status);
            Assert.Null(result.Plain);
        }
    }

    [Fact]
    public void AlteredCiphertext_WithAWrongPassphrase_NeverOpens()
    {
        var sealedBytes = Seal(SampleBackup());

        var result = Open(Flip(sealedBytes, HeaderLength + 10), "another passphrase");

        Assert.NotEqual(CloudBackupOpenStatus.Opened, result.Status);
        Assert.Null(result.Plain);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(95)]
    [InlineData(96)]
    [InlineData(100)]
    public void TruncatedFile_IsRefusedAsDamaged(int keep)
    {
        var sealedBytes = Seal(SampleBackup());

        var result = Open(sealedBytes[..keep]);

        Assert.Equal(CloudBackupOpenStatus.Damaged, result.Status);
        Assert.Null(result.Plain);
    }

    [Fact]
    public void FileMissingItsLastByte_IsRefusedAsDamaged()
    {
        var sealedBytes = Seal(SampleBackup());

        var result = Open(sealedBytes[..^1]);

        Assert.Equal(CloudBackupOpenStatus.Damaged, result.Status);
    }

    [Fact]
    public void FileWithExtraBytesAtTheEnd_IsRefusedAsDamaged()
    {
        var sealedBytes = Seal(SampleBackup());

        var result = Open([.. sealedBytes, 0]);

        Assert.Equal(CloudBackupOpenStatus.Damaged, result.Status);
        Assert.Null(result.Plain);
    }

    [Fact]
    public void GarbageInput_IsRefusedAsDamaged()
    {
        var garbage = RandomNumberGenerator.GetBytes(4096);

        Assert.Equal(CloudBackupOpenStatus.Damaged, Open(garbage).Status);
        Assert.Equal(CloudBackupOpenStatus.Damaged, Open(Encoding.UTF8.GetBytes("{\"just\":\"a plain json file\"}")).Status);
    }

    [Fact]
    public void HeaderClaimingAHugeSize_IsRefusedWithoutReadingOrAllocatingThatMuch()
    {
        var sealedBytes = Seal(SampleBackup());
        BinaryPrimitives.WriteUInt32BigEndian(sealedBytes.AsSpan(60, 4), uint.MaxValue);

        var result = Open(sealedBytes);

        Assert.Equal(CloudBackupOpenStatus.TooLarge, result.Status);
        Assert.Null(result.Plain);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(599_999u)]
    [InlineData(10_000_001u)]
    [InlineData(uint.MaxValue)]
    public void HeaderWithAnOutOfRangeIterationCount_IsRefusedBeforeAnySlowWork(uint iterations)
    {
        var sealedBytes = Seal(SampleBackup());
        BinaryPrimitives.WriteUInt32BigEndian(sealedBytes.AsSpan(12, 4), iterations);

        var result = Open(sealedBytes);

        Assert.Equal(CloudBackupOpenStatus.Damaged, result.Status);
    }

    [Fact]
    public void Seal_RefusesAMissingOrShortPassphrase()
    {
        Assert.Throws<ArgumentException>(() => Seal(SampleBackup(), ""));
        Assert.Throws<ArgumentException>(() => Seal(SampleBackup(), "short"));
        Assert.Throws<ArgumentException>(() => Seal(SampleBackup(), "          "));
    }

    [Fact]
    public void Seal_RefusesABackupOverTheSizeBound()
    {
        using var tooBig = new ZeroStream(CloudBackupSealer.MaxPlainBytes + 1L);

        Assert.Throws<InvalidDataException>(() => _sealer.Seal(tooBig, Passphrase));
    }

    [Fact]
    public void SealerIsRegisteredWithTheBackupServices()
    {
        var services = new ServiceCollection();
        MediaEngine.Application.DependencyInjection.TuvimaBackupAreaServiceCollectionExtensions.AddTuvimaBackupAreaServices(services);

        Assert.Contains(services, d => d.ServiceType == typeof(ICloudBackupSealer) && d.ImplementationType == typeof(CloudBackupSealer));
    }

    [Theory]
    [InlineData("", CloudBackupPassphraseLevel.TooShort)]
    [InlineData("short", CloudBackupPassphraseLevel.TooShort)]
    [InlineData("password", CloudBackupPassphraseLevel.Weak)]
    [InlineData("Password123", CloudBackupPassphraseLevel.Weak)]
    [InlineData("aaaaaaaaaaaa", CloudBackupPassphraseLevel.Weak)]
    [InlineData("abcdefghijkl", CloudBackupPassphraseLevel.Weak)]
    [InlineData("correct horse battery staple", CloudBackupPassphraseLevel.Strong)]
    [InlineData("k9#Vx2!qLm7$Rt4@Zp", CloudBackupPassphraseLevel.Strong)]
    public void PassphraseStrength_GivesAPlainHint(string passphrase, CloudBackupPassphraseLevel expected)
    {
        var strength = CloudBackupPassphraseStrength.Estimate(passphrase);

        Assert.Equal(expected, strength.Level);
        Assert.False(string.IsNullOrWhiteSpace(strength.Hint));
    }

    [Fact]
    public void PassphraseStrength_RatesALongerPassphraseNoLowerThanAShorterOne()
    {
        var shorter = CloudBackupPassphraseStrength.Estimate("Tr0ub4dor&3x");
        var longer = CloudBackupPassphraseStrength.Estimate("Tr0ub4dor&3x and then some more words");

        Assert.True(longer.EstimatedBits >= shorter.EstimatedBits);
    }

    /// <summary>A stream of zero bytes of a given length, to test the size bound without holding that much memory.</summary>
    private sealed class ZeroStream(long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var take = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, take);
            _position += take;
            return take;
        }
    }
}
