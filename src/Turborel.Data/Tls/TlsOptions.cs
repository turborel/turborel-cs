// How a connection over TCP uses TLS [CLIENT Connecting] [CLIENT TLS by
// mode]: the authorities it trusts, from a PEM file, the platform's, or
// both; the certificate it presents, if any; the name the server's
// certificate is checked against; how much of the certificate it
// verifies; and the least version of TLS and the key exchange groups.

using System.Collections.Generic;

namespace Turborel.Data.Tls;

/// <summary>How a connection uses TLS.</summary>
public sealed record TlsOptions
{
    /// <summary>Gets the PEM file of the certificate authorities trusted, if any.</summary>
    public string? RootsFile { get; init; }

    /// <summary>
    /// Gets a value indicating whether the platform's authorities are trusted
    /// too: the system's store, or the files SSL_CERT_FILE and SSL_CERT_DIR
    /// name instead, if either is set.
    /// </summary>
    public bool SystemRoots { get; init; }

    /// <summary>Gets the client's certificate and key held in memory, presented in place of <see cref="CertificateFile"/> and <see cref="KeyFile"/>, if any.</summary>
    public TlsCredentials? Credentials { get; init; }

    /// <summary>Gets the PEM file of the client's certificate chain, presented to the server, if any.</summary>
    public string? CertificateFile { get; init; }

    /// <summary>Gets the PEM file of the client certificate's private key.</summary>
    public string? KeyFile { get; init; }

    /// <summary>Gets the name the server's certificate is checked against; the host's if null.</summary>
    public string? ServerName { get; init; }

    /// <summary>Gets a value indicating whether the server's certificate must be signed by an authority trusted.</summary>
    public bool VerifyAuthority { get; init; } = true;

    /// <summary>Gets a value indicating whether the server's certificate must be of the name checked.</summary>
    public bool VerifyName { get; init; } = true;

    /// <summary>Gets the least version of TLS taken: TLS 1.3 alone by default.</summary>
    public TlsVersion LeastVersion { get; init; } = TlsVersion.Tls13;

    /// <summary>Gets the key exchange groups offered, in order, checked as the handshake begins; the platform's TLS offers its own (RULES.md D26).</summary>
    public IReadOnlyList<string> KeyExchange { get; init; } = Tls.KeyExchange.Default;
}
