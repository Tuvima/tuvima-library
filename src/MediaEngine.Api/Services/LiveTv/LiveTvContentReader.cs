using System.IO.Compression;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>
/// Opens a playlist or guide, from a web address or a file on this computer, for reading: size-limited, and a gzip file is unpacked on the
/// way. Every problem comes back as a <see cref="LiveTvSourceException"/> in plain words with no address, login or response in it.
/// </summary>
internal sealed class LiveTvContentReader(ILiveTvHttp http, IConfigurationLoader configuration)
{
    public static readonly string[] PlaylistFileExtensions = [".m3u", ".m3u8", ".txt"];
    public static readonly string[] GuideFileExtensions = [".xml", ".xmltv", ".gz"];

    /// <summary>Opens a location. The caller disposes the result.</summary>
    public async Task<Stream> OpenAsync(string location, bool isFile, long maxBytes, string what, CancellationToken ct)
    {
        Stream raw = isFile ? OpenFile(location, what) : await OpenAddressAsync(location, what, ct).ConfigureAwait(false);
        try
        {
            var limited = new LimitedStream(raw, maxBytes, what);
            var prefix = new byte[2];
            var read = 0;
            while (read < prefix.Length)
            {
                var n = await limited.ReadAsync(prefix.AsMemory(read), ct).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            Stream content = new PrefixedStream(prefix.AsSpan(0, read).ToArray(), limited);
            if (read == 2 && prefix[0] == 0x1F && prefix[1] == 0x8B)
            {
                // The limit counts what is read after unpacking too, so a small file that unpacks to something huge is refused.
                content = new LimitedStream(new GZipStream(content, CompressionMode.Decompress), maxBytes, what);
            }

            return content;
        }
        catch
        {
            await raw.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The shortest check that a location can be reached: used by nothing that stores it.</summary>
    internal static void ValidateLocation(string? location, bool isFile, string[] fileExtensions, string what)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            throw new LiveTvSourceException($"The {what} address or file is missing.");
        }

        if (isFile)
        {
            if (!Path.IsPathFullyQualified(location.Trim()))
            {
                throw new LiveTvSourceException($"The {what} file needs its full path on this computer.");
            }

            if (!fileExtensions.Contains(Path.GetExtension(location.Trim()), StringComparer.OrdinalIgnoreCase))
            {
                throw new LiveTvSourceException($"The {what} file must be one of: {string.Join(", ", fileExtensions)}.");
            }

            return;
        }

        if (!Uri.TryCreate(location.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new LiveTvSourceException($"The {what} address must start with http:// or https://.");
        }
    }

    private static FileStream OpenFile(string location, string what)
    {
        try
        {
            return new FileStream(location.Trim(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The path is the person's own file; the message says what could not be done, not where.
            throw new LiveTvSourceException($"The {what} file could not be opened. Check that it is still there and can be read.");
        }
    }

    private async Task<Stream> OpenAddressAsync(string location, string what, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, configuration.LoadLiveTv().RequestTimeoutSeconds)));
        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, location.Trim());
            response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LiveTvSourceException($"The {what} did not answer in time.");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or UriFormatException)
        {
            // Dropped on purpose: the exception text can hold the host name, and the address can hold a password.
            throw new LiveTvSourceException($"The {what} could not be reached. Check the address and your connection.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new LiveTvSourceException(status switch
            {
                401 or 403 => $"The {what} refused the login. Check the address (it usually holds the user name and password).",
                404 => $"The {what} was not found. Check the address.",
                >= 500 => $"The {what} had a problem of its own. It will be tried again later.",
                _ => $"The {what} did not give the list. Check the address.",
            });
        }

        try
        {
            return new ResponseStream(response, await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private sealed class ResponseStream(HttpResponseMessage response, Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>Reads at most a set number of bytes, then fails with a plain sentence.</summary>
internal sealed class LimitedStream(Stream inner, long maxBytes, string what) : Stream
{
    private long _read;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

    private int Count(int n)
    {
        _read += n;
        if (_read > maxBytes)
        {
            throw new LiveTvSourceException($"The {what} is larger than Library will read ({maxBytes / (1024 * 1024)} MB).");
        }

        return n;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>A stream that first gives back bytes already read from the front of another.</summary>
internal sealed class PrefixedStream(byte[] prefix, Stream rest) : Stream
{
    private int _position;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_position < prefix.Length)
        {
            var n = Math.Min(buffer.Length, prefix.Length - _position);
            prefix.AsSpan(_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }

        return rest.Read(buffer);
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position < prefix.Length)
        {
            var n = Math.Min(buffer.Length, prefix.Length - _position);
            prefix.AsSpan(_position, n).CopyTo(buffer.Span);
            _position += n;
            return ValueTask.FromResult(n);
        }

        return rest.ReadAsync(buffer, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            rest.Dispose();
        }

        base.Dispose(disposing);
    }
}
