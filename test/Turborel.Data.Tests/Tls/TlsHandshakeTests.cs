// TLS begun with a server of the test's own on loopback, its certificate
// the test's authority issued: taken when trusted and of the name checked,
// refused, saying why, otherwise; the client's certificate presented
// [CLIENT Connecting].

using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Turborel.Data.Tls;
using Xunit;

namespace Turborel.Data.Tests.Tls;

/// <summary>
/// Tests of <see cref="TlsHandshake"/> and <see cref="TlsTarget"/>, run
/// alone: macOS's Network.framework fails a handshake now and then, OSStatus
/// -1, while many run at once.
/// </summary>
[Collection(typeof(TlsSwitches))]
public sealed class TlsHandshakeTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("turborel-cs-tls-");
    private readonly TestCertificates _certificates;

    // The least version these tests ask: their own server's TLS on macOS
    // speaks TLS 1.2 at most, Network.framework being the client's alone.
    private static TlsVersion Least { get; } = OperatingSystem.IsMacOS() ? TlsVersion.Tls12 : TlsVersion.Tls13;

    /// <summary>Initializes a new instance of the <see cref="TlsHandshakeTests"/> class, its certificates made.</summary>
    public TlsHandshakeTests()
    {
        _certificates = TestCertificates.Make(_directory.FullName);
    }

    /// <inheritdoc/>
    public void Dispose() => _directory.Delete(recursive: true);

    /// <summary>A server trusted and of the name checked is taken, its certificate given to bind; the client's is presented.</summary>
    [Fact]
    [Verifies("[CLIENT Connecting]")]
    public async Task TrustedServerIsTaken()
    {
        var options = new TlsOptions
        {
            LeastVersion = Least,
            RootsFile = _certificates.AuthorityFile,
            CertificateFile = _certificates.ClientFile,
            KeyFile = _certificates.ClientKeyFile,
        };
        X509Certificate? presented = null;

        await Serve(async tls => presented = tls.RemoteCertificate, async port =>
        {
            (Stream stream, TlsChannel? channel) = await new TlsTarget("localhost", port, options).OpenAsync(TimeSpan.FromSeconds(10), default);
            await stream.DisposeAsync();
            Assert.NotNull(channel?.Certificate);
        });
        Assert.Equal("CN=ANN", presented?.Subject);
    }

    /// <summary>
    /// TLS 1.3 alone is asked by default, and negotiated, as CI checks on
    /// Linux and Windows, and the live tests on macOS on Network.framework,
    /// which is the client's alone, so the test's own server speaks TLS 1.2
    /// there (<see cref="TlsSwitchTests"/> tests macOS without it). A
    /// server of TLS 1.2 alone refuses it, and is taken with TLS 1.2 named.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Versions and key exchange]")]
    [Verifies("[DESIGN] D26")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA5398:Avoid hardcoded SslProtocols values",
        Justification = "R-LINT-3: the test's server takes TLS 1.2 alone, to show the least version taken")]
    public async Task TlsOneThreeAloneUnlessTwoIsNamed()
    {
        var trusted = new TlsOptions { RootsFile = _certificates.AuthorityFile };
        if (!OperatingSystem.IsMacOS())
        {
            System.Security.Authentication.SslProtocols negotiated = default;
            await Serve(async tls => negotiated = tls.SslProtocol, async port => await (await new TlsTarget("localhost", port, trusted).OpenAsync(TimeSpan.FromSeconds(10), default)).Stream.DisposeAsync());
            Assert.Equal(System.Security.Authentication.SslProtocols.Tls13, negotiated);
            await Serve(_ => Task.CompletedTask, async port => _ = Wire.Fails(() => new TlsTarget("localhost", port, trusted).OpenAsync(TimeSpan.FromSeconds(10), default).GetAwaiter().GetResult()), System.Security.Authentication.SslProtocols.Tls12);
        }

        TlsOptions twelve = trusted with { LeastVersion = TlsVersion.Tls12 };
        System.Security.Authentication.SslProtocols old = default;
        await Serve(async tls => old = tls.SslProtocol, async port => await (await new TlsTarget("localhost", port, twelve).OpenAsync(TimeSpan.FromSeconds(10), default)).Stream.DisposeAsync(), System.Security.Authentication.SslProtocols.Tls12);
        Assert.Equal(System.Security.Authentication.SslProtocols.Tls12, old);
        Assert.Equal("08001", Assert.Throws<TurborelException>(() => new TlsTarget("localhost", 1, trusted with { KeyExchange = ["X448"] }).OpenAsync(null, TestContext.Current.CancellationToken).GetAwaiter().GetResult()).SqlState);
    }

    /// <summary>
    /// A certificate and key held in memory are presented in place of the
    /// files, read from PEM text; replaced, the next connection presents
    /// the new one; one with no key, a key not its own, or one expired is
    /// refused before any connection, 08001.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT A certificate held in memory]")]
    [Verifies("[CLIENT Replacing credentials]")]
    public async Task CredentialsHeldInMemoryArePresented()
    {
        string chain = await File.ReadAllTextAsync(_certificates.ClientFile, TestContext.Current.CancellationToken);
        string serverKey = await File.ReadAllTextAsync(_certificates.ServerKeyFile, TestContext.Current.CancellationToken);
        var credentials = TlsCredentials.FromPem(chain, await File.ReadAllTextAsync(_certificates.ClientKeyFile, TestContext.Current.CancellationToken));
        var options = new TlsOptions { LeastVersion = Least, RootsFile = _certificates.AuthorityFile, Credentials = credentials };
        X509Certificate? presented = null;
        await Serve(async tls => presented = tls.RemoteCertificate, async port => await (await new TlsTarget("localhost", port, options).OpenAsync(TimeSpan.FromSeconds(10), default)).Stream.DisposeAsync());
        Assert.Equal("CN=ANN", presented?.Subject);

        using var bobKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var bobRequest = new CertificateRequest("CN=BOB", bobKey, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using X509Certificate2 bob = bobRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        credentials.Replace(bob);
        Assert.Equal("CN=BOB", credentials.Certificate.Subject);
        await Serve(async tls => presented = tls.RemoteCertificate, async port => await (await new TlsTarget("localhost", port, options).OpenAsync(TimeSpan.FromSeconds(10), default)).Stream.DisposeAsync());
        Assert.Equal("CN=BOB", presented?.Subject);

        using X509Certificate2 keyless = X509CertificateLoader.LoadCertificate(bob.RawData);
        using X509Certificate2 expired = bobRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-3), DateTimeOffset.UtcNow.AddDays(-2));
        foreach (Action refused in new Action[]
        {
            () => _ = new TlsCredentials(keyless),
            () => credentials.Replace(expired),
            () => TlsCredentials.FromPem(chain, serverKey),
        })
        {
            Assert.Equal("08001", Assert.Throws<TurborelException>(refused).SqlState);
        }
    }

    /// <summary>A server of another name, or whose certificate no authority trusted issued, is refused, saying why and what to do.</summary>
    [Fact]
    [Verifies("[CLIENT Connecting]")]
    [Verifies("[CLIENT TLS by mode]")]
    public async Task UntrustedServerIsRefused()
    {
        var otherName = new TlsOptions { LeastVersion = Least, RootsFile = _certificates.AuthorityFile, ServerName = "elsewhere" };
        var otherAuthority = new TlsOptions { LeastVersion = Least, RootsFile = _certificates.ClientFile };

        foreach ((TlsOptions options, string why) in new[] { (otherName, "not of the name checked"), (otherAuthority, "not issued by an authority trusted") })
        {
            await Serve(_ => Task.CompletedTask, async port =>
            {
                TurborelException failure = await Assert.ThrowsAsync<TurborelException>(
                    () => new TlsTarget("localhost", port, options).OpenAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                Assert.Contains(why, failure.Message, StringComparison.Ordinal);
                Assert.Contains("trust the authority that signed it by tls_roots", failure.Message, StringComparison.Ordinal);
                Assert.Equal(Wire.FailedState, failure.SqlState);
            });
        }
    }

    /// <summary>A client certificate is presented with its key: one named without it is refused before the handshake.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Connecting]")]
    public async Task CertificateNeedsItsKey()
    {
        var keyless = new TlsOptions { LeastVersion = Least, RootsFile = _certificates.AuthorityFile, CertificateFile = _certificates.ClientFile };

        await Serve(_ => Task.CompletedTask, async port =>
        {
            TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => new TlsTarget("localhost", port, keyless).OpenAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Contains("presented with its key, and none is named", refused.Message, StringComparison.Ordinal);
        });
    }

    /// <summary>With nothing verified, as under prefer and require, any certificate is taken; with nothing trusted, none can be verified.</summary>
    [Fact]
    [Verifies("[CLIENT Connecting]")]
    public async Task VerifyingNothingTakesAnyCertificate()
    {
        var unverified = new TlsOptions { LeastVersion = Least, VerifyAuthority = false };

        await Serve(_ => Task.CompletedTask, async port =>
        {
            (Stream stream, _) = await new TlsTarget("127.0.0.1", port, unverified).OpenAsync(TimeSpan.FromSeconds(10), default);
            await stream.DisposeAsync();
        });
        Wire.Fails(() => new TlsTarget("localhost", 1, new TlsOptions()).OpenAsync(null, default).GetAwaiter().GetResult());
    }

    /// <summary>
    /// The platform's authorities are the files SSL_CERT_FILE names, in
    /// place of the system's store, when it is set; the system's store,
    /// which never issued the test's server, when neither variable is.
    /// </summary>
    [Fact]
    [Verifies("[CLIENT Connecting]")]
    public async Task PlatformAuthoritiesAreTheVariablesFiles()
    {
        var platform = new TlsOptions { LeastVersion = Least, SystemRoots = true };
        string? file = Environment.GetEnvironmentVariable(TlsHandshake.CertFileVariable);
        string? directory = Environment.GetEnvironmentVariable(TlsHandshake.CertDirVariable);
        try
        {
            Environment.SetEnvironmentVariable(TlsHandshake.CertFileVariable, _certificates.AuthorityFile);
            Environment.SetEnvironmentVariable(TlsHandshake.CertDirVariable, null);
            await Serve(_ => Task.CompletedTask, async port =>
            {
                (Stream stream, _) = await new TlsTarget("localhost", port, platform).OpenAsync(TimeSpan.FromSeconds(10), default);
                await stream.DisposeAsync();
            });

            Environment.SetEnvironmentVariable(TlsHandshake.CertFileVariable, null);
            await Serve(_ => Task.CompletedTask, async port =>
            {
                TurborelException failure = await Assert.ThrowsAsync<TurborelException>(
                    () => new TlsTarget("localhost", port, platform).OpenAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                Assert.Contains("not issued by an authority trusted", failure.Message, StringComparison.Ordinal);
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(TlsHandshake.CertFileVariable, file);
            Environment.SetEnvironmentVariable(TlsHandshake.CertDirVariable, directory);
        }
    }

    // The test's server takes a client presenting a certificate or none:
    // which one is the client's own concern.
    private static bool AnyClient(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors) =>
        errors != SslPolicyErrors.RemoteCertificateNameMismatch;

    private Task Serve(Func<SslStream, Task> serve, Func<int, Task> client) => Serve(serve, client, System.Security.Authentication.SslProtocols.None);

    // Serves one TLS exchange with the client, made again, up to three
    // times, where macOS's Network.framework fails it under load with
    // OSStatus -1, a fault of the platform's TLS, not of the exchange.
    private async Task Serve(Func<SslStream, Task> serve, Func<int, Task> client, System.Security.Authentication.SslProtocols protocols)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await ServeOnceAsync(serve, client, protocols);
                return;
            }
            catch (Exception e) when (attempt < 3 && e.ToString().Contains("OSStatus -1", StringComparison.Ordinal))
            {
                // Made again.
            }
        }
    }

    private async Task ServeOnceAsync(Func<SslStream, Task> serve, Func<int, Task> client, System.Security.Authentication.SslProtocols protocols)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var pem = X509Certificate2.CreateFromPemFile(_certificates.ServerFile, _certificates.ServerKeyFile);
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
        var served = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync();
            await using var tls = new SslStream(accepted.GetStream(), false, AnyClient);
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate, ClientCertificateRequired = true, EnabledSslProtocols = protocols });
                await serve(tls);
                await FakeServer.EndAsync(accepted, tls);
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
            {
                // The client refused the server, as the test means it to.
            }
        });
        await client(port);
        await served;
    }
}
