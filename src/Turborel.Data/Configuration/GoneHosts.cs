// The hosts that answered SQLSTATE TBS01, a database whose store a newer
// opener took, or TBR04, a member removed from its replica group, each
// serving nothing until it is stopped (RULES.md D32)
// [CLIENT Several servers]: shared by every connection the same settings
// make, a pool's among them, so none sends to such a server again on its
// own; each round of the hosts passes them as gone.

using System.Collections.Concurrent;

namespace Turborel.Data.Configuration;

/// <summary>The hosts settings take as gone, as one answered SQLSTATE TBS01 or TBR04.</summary>
public sealed class GoneHosts
{
    private readonly ConcurrentDictionary<ServerHost, bool> _gone = new();

    /// <summary>Gets how many hosts are gone.</summary>
    public int Count => _gone.Count;

    /// <summary>Whether <paramref name="host"/> is gone.</summary>
    /// <param name="host">The host.</param>
    /// <returns>Whether it is.</returns>
    public bool Contains(ServerHost host) => _gone.ContainsKey(host);

    /// <summary>Takes no host as gone, as once the program knows the servers serve again.</summary>
    public void Clear() => _gone.Clear();

    /// <summary>Takes <paramref name="host"/> as gone.</summary>
    /// <param name="host">The host.</param>
    internal void Add(ServerHost host) => _gone[host] = true;
}
