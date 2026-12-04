// A client certificate and its key held in memory, presented over TLS in
// place of the files tls_certificate and tls_key name, as turborel-client's
// Credentials are [CLIENT A certificate held in memory] [CLIENT Replacing
// credentials]: refused before any connection if it has no key, its key is
// not its own, or it has expired; replaced for the connections made after,
// those made going on with the one they presented. No setting, URI, service
// file or environment variable names one, as each is text a program may
// show.

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Turborel.Data.Tls;

/// <summary>A client certificate, its chain and its key held in memory, shared by the settings and pools that hold it.</summary>
public sealed class TlsCredentials
{
    private (X509Certificate2 Certificate, X509Certificate2Collection Chain) _held;

    /// <summary>Initializes a new instance of the <see cref="TlsCredentials"/> class of a certificate that holds its key.</summary>
    /// <param name="certificate">The client's certificate, holding its private key.</param>
    /// <param name="chain">The certificates between it and the authority, if any.</param>
    /// <exception cref="TurborelException">SQLSTATE 08001 if it holds no private key, or has expired.</exception>
    public TlsCredentials(X509Certificate2 certificate, X509Certificate2Collection? chain = null)
    {
        _held = Checked(certificate, chain);
    }

    /// <summary>Gets the certificate presented now.</summary>
    public X509Certificate2 Certificate => _held.Certificate;

    /// <summary>Gets the certificates between it and the authority.</summary>
    public X509Certificate2Collection Chain => _held.Chain;

    /// <summary>Gives credentials of a PEM certificate chain, the client's own first, and its PEM key, PKCS #8, PKCS #1 or SEC1.</summary>
    /// <param name="chain">The chain's PEM text.</param>
    /// <param name="key">The key's PEM text.</param>
    /// <returns>The credentials.</returns>
    /// <exception cref="TurborelException">SQLSTATE 08001 if the chain holds no certificate, the key cannot be read or is not the certificate's, or the certificate has expired.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The certificate made is held by the credentials given back, which present it.")]
    public static TlsCredentials FromPem(string chain, string key)
    {
        Misuse.ThrowIfNull(chain);
        Misuse.ThrowIfNull(key);
        X509Certificate2 certificate;
        var rest = new X509Certificate2Collection();
        try
        {
            certificate = X509Certificate2.CreateFromPem(chain, key);
            rest.ImportFromPem(chain);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            throw new TurborelException(-919, "08001", $"[DESIGN] the certificate and key held in memory cannot be presented: {e.Message}", e);
        }

        rest.RemoveAt(0);
        return new TlsCredentials(certificate, rest);
    }

    /// <summary>Puts another certificate in place, presented by each connection made after; those made go on with the one they presented.</summary>
    /// <param name="certificate">The client's certificate, holding its private key.</param>
    /// <param name="chain">The certificates between it and the authority, if any.</param>
    /// <exception cref="TurborelException">SQLSTATE 08001 if it holds no private key, or has expired.</exception>
    public void Replace(X509Certificate2 certificate, X509Certificate2Collection? chain = null) => _held = Checked(certificate, chain);

    /// <summary>The certificate and chain presented now, the certificate checked again for its time.</summary>
    /// <returns>Them.</returns>
    /// <exception cref="TurborelException">SQLSTATE 08001 if the certificate has expired since.</exception>
    internal (X509Certificate2 Certificate, X509Certificate2Collection Chain) Presented() => Checked(_held.Certificate, _held.Chain);

    // A certificate that holds its key and has not expired.
    private static (X509Certificate2, X509Certificate2Collection) Checked(X509Certificate2 certificate, X509Certificate2Collection? chain)
    {
        Misuse.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
        {
            throw new TurborelException(-919, "08001", $"[DESIGN] the client certificate of {certificate.Subject} held in memory has no private key");
        }

        DateTime notAfter = certificate.NotAfter.ToUniversalTime();
        return DateTime.UtcNow > notAfter
            ? throw new TurborelException(-919, "08001", string.Create(CultureInfo.InvariantCulture, $"the client certificate of {certificate.Subject} expired at {notAfter:yyyy-MM-dd HH:mm:ss} UTC"))
            : (certificate, chain ?? []);
    }
}
