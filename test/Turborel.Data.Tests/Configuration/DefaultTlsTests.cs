// The defaults of TLS (RULES.md D28) [CLIENT Where settings come from]
// [CLIENT TLS by mode]: over TCP verify-full, a channel bound by SCRAM
// required over TLS the mode verifies and preferred elsewhere,
// TURBOREL_TLS_ROOTS naming the authorities; a local socket alone trusting
// none; and each refusal of the default saying why and what to do.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Configuration;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Turborel.Data.Tls;
using Xunit;

namespace Turborel.Data.Tests.Configuration;

/// <summary>Tests of the default TLS mode and channel binding.</summary>
public sealed class DefaultTlsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("turborel-cs-default-");

    /// <inheritdoc/>
    public void Dispose() => _directory.Delete(recursive: true);

    /// <summary>
    /// Settings that name neither take verify-full and leave the binding to
    /// <see cref="ConnectionSettings.BindingFor"/>: required for SCRAM over
    /// TLS the mode verifies, preferred over TLS it does not, without TLS,
    /// or of a mechanism that binds nothing; a binding named is taken.
    /// TURBOREL_TLS_ROOTS names the authorities trusted.
    /// </summary>
    [Fact]
    [Verifies("[CLIENT Where settings come from]")]
    [Verifies("[CLIENT TLS by mode]")]
    [Verifies("[DESIGN] D28")]
    public void TheDefaultVerifiesAndBinds()
    {
        ConnectionSettings Of(string query, Dictionary<string, string>? env = null) =>
            ConnectionSettings.ResolveIn(ConnectionOptions.FromUri("turborel://ann@db/" + query), name => env?.GetValueOrDefault(name));

        ConnectionSettings verified = Of(string.Empty);
        Assert.Equal((TlsMode.VerifyFull, (ChannelBinding?)null), (verified.TlsMode, verified.ChannelBinding));
        Assert.Equal(
            (ChannelBinding.Require, ChannelBinding.Prefer, ChannelBinding.Prefer),
            (verified.BindingFor(binds: true, overTls: true), verified.BindingFor(binds: false, overTls: true), verified.BindingFor(binds: true, overTls: false)));
        Assert.Equal(ChannelBinding.Require, Of("?tls_mode=verify-ca").BindingFor(binds: true, overTls: true));
        Assert.Equal(ChannelBinding.Prefer, Of("?tls_mode=require").BindingFor(binds: true, overTls: true));
        Assert.Equal(ChannelBinding.Require, Of("?tls_mode=require&channel_binding=require").BindingFor(binds: true, overTls: true));
        Assert.Equal(ChannelBinding.Disable, Of("?channel_binding=disable").BindingFor(binds: true, overTls: true));
        Assert.Equal("ca.pem", Of(string.Empty, new() { ["TURBOREL_TLS_ROOTS"] = "ca.pem" }).Tls.Roots);
        Assert.Null(Of(string.Empty, new() { ["TURBOREL_TLS_ROOTS"] = string.Empty }).Tls.Roots);
    }

    /// <summary>The default with no authority trusted is refused before any connection, saying to trust one by tls_roots or name a weaker mode knowingly.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Where settings come from]")]
    [Verifies("[CLIENT TLS by mode]")]
    [Verifies("[DESIGN] D28")]
    public async Task NoAuthorityTrustedSaysWhatToDo()
    {
        ConnectionOptions options = new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, "127.0.0.1:1").Set(ConnectionOptions.Passfile, "/nonexistent");
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => ConnectionSettings.ResolveIn(options, _ => null).ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal("08006", refused.SqlState);
        Assert.Equal(
            "[DESIGN] no certificate authority is trusted, and tls_mode verify-full verifies the server's certificate: name the PEM file of the authority that signed it by tls_roots (the turborel command's --tls FILE), or trust the platform's by tls_system_roots (--tls-system-roots), or choose a weaker tls_mode knowingly (--tls-mode), as require, which encrypts without verifying, or disable, which is plain TCP",
            refused.Message);
    }

    /// <summary>Settings of a local socket alone trust no authority, whatever the mode: a socket takes no TLS.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT TLS by mode]")]
    public async Task ALocalSocketAloneNeedsNoAuthority()
    {
        string socket = Path.Combine(_directory.FullName, "none");
        ConnectionOptions options = new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, socket).Set(ConnectionOptions.Passfile, "/nonexistent");
        TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() => ConnectionSettings.ResolveIn(options, _ => null).ConnectAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain("certificate authority", failed.Message, StringComparison.Ordinal);
    }

    /// <summary>A server that answers the handshake with no TLS is refused under the default, saying to offer TLS or connect in the clear knowingly.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Where settings come from]")]
    [Verifies("[CLIENT TLS by mode]")]
    [Verifies("[DESIGN] D28")]
    public async Task AServerOfferingNoTlsSaysWhatToDo()
    {
        var certificates = TestCertificates.Make(_directory.FullName);
        await using var server = FakeServer.Start(async peer =>
        {
            byte[] hello = new byte[5];
            await peer.Stream.ReadExactlyAsync(hello);
            await peer.WriteAsync('E', Replies.Error(-919, "08006"));
        });
        ConnectionOptions options = new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, $"127.0.0.1:{server.Port}")
            .Set(ConnectionOptions.Passfile, "/nonexistent").Set(ConnectionOptions.TlsRoots, certificates.AuthorityFile).Set(ConnectionOptions.TlsLeastVersion, TlsVersions.Least == TlsVersion.Tls12 ? "1.2" : "1.3");
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => ConnectionSettings.ResolveIn(options, _ => null).ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Contains("the server offers no TLS here: offer it by the server's SERVER.TLS, or connect over plain TCP knowingly", refused.Message, StringComparison.Ordinal);
        await server.PlayedAsync();
    }

    /// <summary>A handshake failing by an exception of a kind the platform's TLS throws alone, as Network.framework's on macOS, is a connection failure all the same.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT TLS by mode]")]
    public async Task AnyHandshakeFailureIsAConnectionFailure()
    {
        TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() =>
            TlsHandshake.SecureAsync(new Refusing(), "localhost", new TlsOptions { VerifyAuthority = false, VerifyName = false, LeastVersion = TlsVersions.Least }, null, TestContext.Current.CancellationToken));
        Assert.Equal(("08006", "[DESIGN] the TLS handshake failed: the platform's own; the server offers no TLS here"), (failed.SqlState, failed.Message[..failed.Message.IndexOf(':', 39)]));
        Assert.IsType<NotSupportedException>(failed.InnerException);
    }

    /// <summary>A server that sends nothing, or a byte that begins no TLS record, offers no TLS; one that sends a record, as an alert, failed another way, which has no advice.</summary>
    [Fact]
    [Verifies("[CLIENT TLS by mode]")]
    public void OtherFailuresHaveNoAdvice()
    {
        Assert.Equal(string.Empty, TlsHandshake.Advice(null, 21));
        Assert.StartsWith("; the server offers no TLS", TlsHandshake.Advice(null, null), StringComparison.Ordinal);
        Assert.StartsWith("; the server offers no TLS", TlsHandshake.Advice(null, (byte)'E'), StringComparison.Ordinal);
    }

    // A stream whose every read and write fails by an exception no TLS
    // failure is.
    private sealed class Refusing : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("the platform's own");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, System.Threading.CancellationToken cancellationToken = default) => throw new NotSupportedException("the platform's own");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken) => throw new NotSupportedException("the platform's own");

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("the platform's own");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, System.Threading.CancellationToken cancellationToken = default) => throw new NotSupportedException("the platform's own");

        public override Task WriteAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken) => throw new NotSupportedException("the platform's own");
    }
}
