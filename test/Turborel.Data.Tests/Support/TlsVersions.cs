// The least version of TLS the tests ask for: TLS 1.3 alone, the default,
// but on macOS, whose .NET has no TLS 1.3, TLS 1.2 too (RULES.md D26).

using System;
using Turborel.Data.Tls;

namespace Turborel.Data.Tests.Support;

/// <summary>The TLS versions the tests ask for on this platform.</summary>
internal static class TlsVersions
{
    /// <summary>Gets the least version: TLS 1.2 on macOS, else TLS 1.3.</summary>
    internal static TlsVersion Least { get; } = OperatingSystem.IsMacOS() ? TlsVersion.Tls12 : TlsVersion.Tls13;

    /// <summary>Gets the setting a URI's query adds for it, beginning with <c>&amp;</c>; none where TLS 1.3 is had.</summary>
    internal static string Setting { get; } = OperatingSystem.IsMacOS() ? "&tls_least_version=1.2" : string.Empty;
}
