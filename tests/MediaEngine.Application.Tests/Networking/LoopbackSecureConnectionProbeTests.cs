using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MediaEngine.Application.Networking;

namespace MediaEngine.Application.Tests;

public sealed class LoopbackSecureConnectionProbeTests
{
    [Fact]
    public async Task Probe_IsTrueOnlyWhenTheSecureConnectionPresentsTheStoredCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(5));
        using var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    await using var ssl = new SslStream(client.GetStream());
                    await ssl.AuthenticateAsServerAsync(certificate, false, false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
                {
                    // A probe that hung up early; the next one is served.
                }
            }
        });

        var probe = new LoopbackSecureConnectionProbe();
        Assert.True(await probe.AnswersWithAsync(port, certificate.Thumbprint, CancellationToken.None));
        Assert.False(await probe.AnswersWithAsync(port, new string('0', 40), CancellationToken.None));

        await stop.CancelAsync();
        listener.Stop();
        await server;
        Assert.False(await probe.AnswersWithAsync(port, certificate.Thumbprint, CancellationToken.None));
    }
}
