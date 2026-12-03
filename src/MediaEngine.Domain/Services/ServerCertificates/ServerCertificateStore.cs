using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MediaEngine.Domain.Services.ServerCertificates;

/// <summary>Where this server's certificate stands.</summary>
public enum ServerCertificateState
{
    /// <summary>No certificate and no request waiting for one.</summary>
    None,

    /// <summary>A request was made and its certificate has not been installed yet.</summary>
    Pending,

    /// <summary>A certificate is installed and in date.</summary>
    Ready,

    /// <summary>A certificate is installed but its dates have passed.</summary>
    Expired,
}

/// <summary>A plain summary of the stored certificate. It never carries the key.</summary>
public sealed record ServerCertificateStatus(
    ServerCertificateState State,
    string? Hostname,
    DateTimeOffset? NotBefore,
    DateTimeOffset? NotAfter)
{
    /// <summary>
    /// True when a third of the certificate's life or less is left (certificate lifetimes keep shrinking, so renewal is by
    /// fraction, never a fixed number of days) or there is no usable certificate at all.
    /// </summary>
    public bool RenewalDue(DateTimeOffset now)
    {
        if (State is not ServerCertificateState.Ready || NotBefore is not { } from || NotAfter is not { } until)
        {
            return State is not ServerCertificateState.Pending;
        }

        return until - now <= (until - from) / 3;
    }
}

/// <summary>The certificate the secure connection presents: the server's own certificate and any certificates above it.</summary>
public sealed class ServerCertificateBundle
{
    private readonly Lazy<System.Net.Security.SslStreamCertificateContext> _context;

    public ServerCertificateBundle(X509Certificate2 leaf, X509Certificate2Collection intermediates)
    {
        Leaf = leaf;
        Intermediates = intermediates;
        // Built once per certificate, sending the certificates above the server's own so clients can complete the chain
        // without fetching anything (offline: true).
        _context = new Lazy<System.Net.Security.SslStreamCertificateContext>(() =>
            System.Net.Security.SslStreamCertificateContext.Create(leaf, intermediates, offline: true));
    }

    /// <summary>What a secure connection presents: the certificate with its chain.</summary>
    public System.Net.Security.SslStreamCertificateContext Context => _context.Value;

    public X509Certificate2 Leaf { get; }

    public X509Certificate2Collection Intermediates { get; }
}

/// <summary>
/// Holds the server's own private key and the certificate Tuvima orders for it (built-in HTTPS and router door spec, B1 and B2).
/// The key is made here, at home, and only a signing request leaves; it is never written anywhere but this folder. The folder
/// is the Engine's protected key folder (the one already left out of every backup), shared by the Engine and the Dashboard,
/// so a restored Library always asks for a new certificate.
/// </summary>
public sealed class ServerCertificateStore
{
    public const string CurrentFileName = "current.pem";
    public const string PendingKeyFileName = "pending.key";
    public const string PendingHostFileName = "pending.host";

    private readonly string _folder;
    private readonly object _gate = new();

    public ServerCertificateStore(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _folder = folder;
    }

    /// <summary>The folder holding the key and certificate (kept out of backups).</summary>
    public string Folder => _folder;

    /// <summary>The file whose change tells a running secure connection to pick up a new certificate.</summary>
    public string CurrentPath => Path.Combine(_folder, CurrentFileName);

    /// <summary>
    /// Makes a fresh key for <paramref name="hostname"/>, keeps it in the protected folder and returns the PEM signing request.
    /// A request already waiting is replaced.
    /// </summary>
    public string CreateSigningRequest(string hostname)
    {
        var name = NormalizeHostname(hostname);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName($"CN={name}"), key, HashAlgorithmName.SHA256);
        var alternativeNames = new SubjectAlternativeNameBuilder();
        alternativeNames.AddDnsName(name);
        request.CertificateExtensions.Add(alternativeNames.Build());

        lock (_gate)
        {
            Directory.CreateDirectory(_folder);
            WritePrivate(Path.Combine(_folder, PendingKeyFileName), key.ExportPkcs8PrivateKeyPem());
            WritePrivate(Path.Combine(_folder, PendingHostFileName), name);
        }

        return request.CreateSigningRequestPem();
    }

    /// <summary>
    /// Installs the certificate chain Tuvima returned for the waiting request. It must match the waiting key and name and be in
    /// date; otherwise nothing changes and an <see cref="InvalidDataException"/> says why. The key and chain are written as one
    /// file in one step, so a running secure connection never sees one without the other.
    /// </summary>
    public ServerCertificateStatus InstallChain(string chainPem, DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainPem);
        lock (_gate)
        {
            var keyPath = Path.Combine(_folder, PendingKeyFileName);
            var hostPath = Path.Combine(_folder, PendingHostFileName);
            if (!File.Exists(keyPath) || !File.Exists(hostPath))
            {
                throw new InvalidDataException("There is no waiting certificate request to install this certificate for.");
            }

            var keyPem = File.ReadAllText(keyPath);
            var hostname = File.ReadAllText(hostPath).Trim();
            var certificates = ParseChain(chainPem);
            var leaf = certificates[0];

            using var key = ECDsa.Create();
            key.ImportFromPem(keyPem);
            using var leafKey = leaf.GetECDsaPublicKey();
            if (leafKey is null
                || !leafKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo()))
            {
                throw new InvalidDataException("This certificate was not made for this server's key.");
            }

            if (!CoversName(leaf, hostname))
            {
                throw new InvalidDataException("This certificate does not cover this server's address.");
            }

            var moment = now ?? DateTimeOffset.UtcNow;
            if (moment < new DateTimeOffset(leaf.NotBefore).AddMinutes(-5) || moment > new DateTimeOffset(leaf.NotAfter))
            {
                throw new InvalidDataException("This certificate is not in date.");
            }

            var combined = new StringBuilder();
            foreach (var certificate in certificates)
            {
                combined.AppendLine(certificate.ExportCertificatePem());
            }

            combined.AppendLine(keyPem.Trim());
            Directory.CreateDirectory(_folder);
            WritePrivate(CurrentPath, combined.ToString());
            File.Delete(keyPath);
            File.Delete(hostPath);
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }

            return GetStatus(moment);
        }
    }

    /// <summary>Reads the installed certificate and its key for the secure connection; null when none is installed.</summary>
    public ServerCertificateBundle? LoadCurrent()
    {
        string pem;
        lock (_gate)
        {
            if (!File.Exists(CurrentPath))
            {
                return null;
            }

            pem = File.ReadAllText(CurrentPath);
        }

        var certificates = ParseChain(pem);
        var keyPem = ExtractPrivateKeyPem(pem)
            ?? throw new InvalidDataException("The stored certificate has no key.");
        using var withKey = X509Certificate2.CreateFromPem(certificates[0].ExportCertificatePem(), keyPem);
        // Re-reading it as a PKCS #12 file makes the key usable by the Windows secure-channel layer, which cannot use a key
        // that only exists in memory.
        var leaf = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
        var intermediates = new X509Certificate2Collection();
        for (var index = 1; index < certificates.Count; index++)
        {
            intermediates.Add(certificates[index]);
        }

        certificates[0].Dispose();
        return new ServerCertificateBundle(leaf, intermediates);
    }

    /// <summary>Where the certificate stands, without ever returning the key.</summary>
    public ServerCertificateStatus GetStatus(DateTimeOffset? now = null)
    {
        var moment = now ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (File.Exists(CurrentPath))
            {
                var certificates = ParseChain(File.ReadAllText(CurrentPath));
                var leaf = certificates[0];
                var from = new DateTimeOffset(leaf.NotBefore);
                var until = new DateTimeOffset(leaf.NotAfter);
                var name = leaf.GetNameInfo(X509NameType.DnsName, forIssuer: false);
                foreach (var certificate in certificates)
                {
                    certificate.Dispose();
                }

                return new ServerCertificateStatus(
                    moment > until ? ServerCertificateState.Expired : ServerCertificateState.Ready,
                    name,
                    from,
                    until);
            }

            var hostPath = Path.Combine(_folder, PendingHostFileName);
            return File.Exists(hostPath) && File.Exists(Path.Combine(_folder, PendingKeyFileName))
                ? new ServerCertificateStatus(ServerCertificateState.Pending, File.ReadAllText(hostPath).Trim(), null, null)
                : new ServerCertificateStatus(ServerCertificateState.None, null, null, null);
        }
    }

    /// <summary>Removes the key, the certificate and any waiting request (used when remote access is turned off for good).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            foreach (var name in new[] { CurrentFileName, PendingKeyFileName, PendingHostFileName })
            {
                var path = Path.Combine(_folder, name);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    internal static string NormalizeHostname(string hostname)
    {
        var name = (hostname ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (name.Length is 0 or > 253
            || name.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '.'))
            || name.Split('.').Any(label => label.Length is 0 or > 63 || label.StartsWith('-') || label.EndsWith('-')))
        {
            throw new ArgumentException("The address is not a valid host name.", nameof(hostname));
        }

        return name;
    }

    private static bool CoversName(X509Certificate2 certificate, string hostname)
    {
        foreach (var extension in certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>())
        {
            if (extension.EnumerateDnsNames().Any(name => string.Equals(name, hostname, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static List<X509Certificate2> ParseChain(string pem)
    {
        var certificates = new List<X509Certificate2>();
        var remaining = pem.AsSpan();
        while (PemEncoding.TryFind(remaining, out var fields))
        {
            var label = remaining[fields.Label];
            if (label.SequenceEqual("CERTIFICATE"))
            {
                certificates.Add(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(remaining[fields.Base64Data].ToString())));
            }

            remaining = remaining[fields.Location.End..];
        }

        return certificates.Count == 0
            ? throw new InvalidDataException("No certificate was found.")
            : certificates;
    }

    private static string? ExtractPrivateKeyPem(string pem)
    {
        var remaining = pem.AsSpan();
        while (PemEncoding.TryFind(remaining, out var fields))
        {
            if (remaining[fields.Label].SequenceEqual("PRIVATE KEY"))
            {
                return remaining[fields.Location].ToString();
            }

            remaining = remaining[fields.Location.End..];
        }

        return null;
    }

    /// <summary>Writes through a temporary file in one step, readable by the owner only where the system supports that.</summary>
    private static void WritePrivate(string path, string content)
    {
        var temporary = path + ".tmp";
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(content);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
