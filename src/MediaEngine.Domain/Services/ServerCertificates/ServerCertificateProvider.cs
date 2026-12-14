using System.Security.Cryptography.X509Certificates;

namespace MediaEngine.Domain.Services.ServerCertificates;

/// <summary>
/// Hands the secure connection the current certificate and notices a replaced one without a restart: it looks at the stored
/// file's change time (at most every few seconds) and loads again when it moved. A certificate that cannot be read keeps the
/// one already loaded, and the failure is reported through <see cref="LoadFailed"/>, never ignored.
/// </summary>
public sealed class ServerCertificateProvider
{
    private static readonly TimeSpan RecheckEvery = TimeSpan.FromSeconds(3);

    private readonly ServerCertificateStore _store;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private ServerCertificateBundle? _bundle;
    private DateTime _loadedFileTimeUtc = DateTime.MinValue;
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    public ServerCertificateProvider(ServerCertificateStore store, TimeProvider? time = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised with the reason when a stored certificate could not be read.</summary>
    public event Action<Exception>? LoadFailed;

    /// <summary>The certificate to present now, or null when none is installed yet.</summary>
    public ServerCertificateBundle? Current
    {
        get
        {
            lock (_gate)
            {
                var now = _time.GetUtcNow();
                if (now - _checkedAt < RecheckEvery && _checkedAt != DateTimeOffset.MinValue)
                {
                    return _bundle;
                }

                _checkedAt = now;
                Refresh();
                return _bundle;
            }
        }
    }

    /// <summary>The leaf certificate for Kestrel's certificate selector.</summary>
    public X509Certificate2? SelectLeaf() => Current?.Leaf;

    private void Refresh()
    {
        var path = _store.CurrentPath;
        if (!File.Exists(path))
        {
            _bundle = null;
            _loadedFileTimeUtc = DateTime.MinValue;
            return;
        }

        var written = File.GetLastWriteTimeUtc(path);
        if (_bundle is not null && written == _loadedFileTimeUtc)
        {
            return;
        }

        try
        {
            _bundle = _store.LoadCurrent();
            _loadedFileTimeUtc = written;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Security.Cryptography.CryptographicException or FormatException)
        {
            // Keep serving the certificate already loaded; report why the new one was not used.
            _loadedFileTimeUtc = written;
            LoadFailed?.Invoke(ex);
        }
    }
}
