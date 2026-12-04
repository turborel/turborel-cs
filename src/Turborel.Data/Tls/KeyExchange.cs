// The least version of TLS a connection takes, and the key exchange groups
// it offers, as turborel-client names them [CLIENT Versions and key
// exchange]: TLS 1.3 alone unless 1.2 is named, and the groups by commas,
// in their order, written in any case. .NET's SslStream takes no list of
// groups for a connection, so the groups are checked and kept, and the
// platform's TLS offers its own (RULES.md D26).

using System;
using System.Collections.Generic;
using System.Linq;

namespace Turborel.Data.Tls;

/// <summary>The least version of TLS a connection takes.</summary>
public enum TlsVersion
{
    /// <summary>TLS 1.2 and TLS 1.3, for a server that has no TLS 1.3.</summary>
    Tls12 = 0,

    /// <summary>TLS 1.3 alone, the default.</summary>
    Tls13 = 1,
}

/// <summary>The key exchange groups a connection may offer, and the least version's words.</summary>
public static class KeyExchange
{
    /// <summary>Gets every group's name, in the order the server lists them.</summary>
    public static IReadOnlyList<string> Names { get; } = ["X25519MLKEM768", "SECP256R1MLKEM768", "MLKEM768", "MLKEM1024", "X25519", "SECP256R1", "SECP384R1"];

    /// <summary>Gets the groups offered unless others are named, the hybrid first.</summary>
    public static IReadOnlyList<string> Default { get; } = ["X25519MLKEM768", "X25519", "SECP256R1", "SECP384R1"];

    /// <summary>Reads the groups <paramref name="text"/> names, by commas, in its order, in any case.</summary>
    /// <param name="text">The list.</param>
    /// <returns>The groups, by their names.</returns>
    /// <exception cref="TurborelException">SQLSTATE 08001 for a list of no group, a name of no group, or a group twice.</exception>
    public static IReadOnlyList<string> Parse(string text)
    {
        Misuse.ThrowIfNull(text);
        return Checked(text.Split(','));
    }

    /// <summary>Checks the groups <paramref name="groups"/> names.</summary>
    /// <param name="groups">The groups.</param>
    /// <returns>The groups, by their names.</returns>
    /// <exception cref="TurborelException">SQLSTATE 08001 for a list of no group, a name of no group, or a group twice.</exception>
    internal static IReadOnlyList<string> Checked(IEnumerable<string> groups)
    {
        var found = new List<string>();
        foreach (string written in groups)
        {
            string name = Names.FirstOrDefault(n => string.Equals(n, written.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw Configuration.ConnectionOptions.Invalid($"[DESIGN] \"{written.Trim()}\" is no key exchange group: one of {string.Join(", ", Names)}");
            found.Add(found.Contains(name) ? throw Configuration.ConnectionOptions.Invalid($"[DESIGN] {name} is named twice") : name);
        }

        return found;
    }

    /// <summary>Reads a least version: 1.2 or 1.3.</summary>
    /// <param name="key">The setting's name.</param>
    /// <param name="text">Its value.</param>
    /// <returns>The version.</returns>
    /// <exception cref="TurborelException">SQLSTATE 08001 for another.</exception>
    internal static TlsVersion Version(string key, string text) => text switch
    {
        "1.2" => TlsVersion.Tls12,
        "1.3" => TlsVersion.Tls13,
        _ => throw Configuration.ConnectionOptions.Invalid($"[DESIGN] {key} is {text}, not one of 1.2, 1.3"),
    };
}
