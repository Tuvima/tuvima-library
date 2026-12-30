using MediaEngine.Storage;

namespace MediaEngine.Api.Http;

// Keep the framework's range handling. Check the live pairing before the first byte,
// after seeks and at most every 256 KiB thereafter. Do not turn revocation into a
// successful short read, since that could also create a false acquisition receipt.
internal sealed class PairedReaderStream(Stream file, ReaderDeliveryRepository readers, Guid device, Guid profile) : Stream
{
    private int _remaining;
    internal static PairedReaderStream Open(HttpContext context, FileInfo file, Guid device, Guid profile)
    {
        var readers = context.RequestServices.GetRequiredService<ReaderDeliveryRepository>();
        var stream = new PairedReaderStream(file.OpenRead(), readers, device, profile);
        context.Response.RegisterForDispose(stream);
        return stream;
    }

    private int Limit(int count)
    {
        if (_remaining == 0)
        {
            if (!readers.Active(device, profile))
            {
                throw new IOException("Reader access ended.");
            }

            _remaining = 256 * 1024;
        }
        return Math.Min(count, _remaining);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = file.Read(buffer, offset, Limit(count));
        _remaining -= read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var read = await file.ReadAsync(buffer[..Limit(buffer.Length)], cancellationToken);
        _remaining -= read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override bool CanRead => file.CanRead;
    public override bool CanSeek => file.CanSeek;
    public override bool CanWrite => false;
    public override long Length => file.Length;
    public override long Position { get => file.Position; set => Seek(value, SeekOrigin.Begin); }
    public override long Seek(long offset, SeekOrigin origin)
    {
        _remaining = 0;
        return file.Seek(offset, origin);
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            file.Dispose();
        }

        base.Dispose(disposing);
    }
}
