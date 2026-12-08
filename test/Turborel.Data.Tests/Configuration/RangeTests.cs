// The range of a cluster a connection is for (RULES.md D36, Turborel's
// D3610 and D3619) [PROTOCOL Capabilities] [CLIENT Several servers]: every
// Hello asks for `range`; the setting `range`, a whole number from 1, is
// Hello's attribute range; a refusal of 08T03 naming the node that writes
// the range is followed at once, as far as three times in a row; 08T05,
// a node of several ranges with none its default, is passed for the next
// host as any refusal is, and 08T04, no longer sent, means nothing.

using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Configuration;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Configuration;

/// <summary>Tests of the range a connection names.</summary>
public sealed class RangeTests
{

    /// <summary>
    /// Every Hello asks for <c>range</c>, a range named or not; a range named
    /// is the attribute range, of its decimal value, from the setting or
    /// TURBOREL_RANGE; one not a whole number from 1 is refused, 08001.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Capabilities]")]
    [Verifies("[CLIENT Where settings come from]")]
    [Verifies("[DESIGN] D36")]
    public async Task EveryHelloAsksForRangeAndARangeIsItsAttribute()
    {
        var hellos = new List<string>();
        await using var server = FakeServer.Start(async peer =>
        {
            hellos.Add(Encoding.UTF8.GetString(await peer.ExpectAsync(RequestKinds.Hello)));
            await peer.ReadyAsync(Capabilities.Range);
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
            await peer.EndAsync();
            (TcpClient client, FakeServer.Peer second) = await peer.AcceptAsync();
            using (client)
            {
                hellos.Add(Encoding.UTF8.GetString(await second.ExpectAsync(RequestKinds.Hello)));
                await second.ReadyAsync(Capabilities.Range);
                _ = await second.ExpectAsync(RequestKinds.Terminate);
                await second.EndAsync();
            }
        });
        NativeConnection plain = await Settings($"127.0.0.1:{server.Port}").ConnectAsync(TestContext.Current.CancellationToken);
        await plain.TerminateAsync(TestContext.Current.CancellationToken);
        ConnectionSettings named = Settings($"127.0.0.1:{server.Port}", null, new() { ["TURBOREL_RANGE"] = "3" });
        Assert.Equal(3UL, named.Range);
        NativeConnection ranged = await named.ConnectAsync(TestContext.Current.CancellationToken);
        await ranged.TerminateAsync(TestContext.Current.CancellationToken);
        await server.PlayedAsync();

        Assert.All(hellos, hello => Assert.Contains("range", hello, StringComparison.Ordinal));
        Assert.Contains("range\u0001\u0000\u0000\u00003", hellos[1], StringComparison.Ordinal);
        foreach (string bad in new[] { "0", "-1", "x", string.Empty })
        {
            TurborelException refused = Assert.Throws<TurborelException>(() => Settings("db", bad));
            Assert.Equal("08001", refused.SqlState);
        }
    }

    /// <summary>The address an 08T03 names: a host and a port, an IPv6 address in brackets; none of no port, an empty host, no detail, or another SQLSTATE.</summary>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D36")]
    public void AnAddressIsAHostAndAPort()
    {
        Assert.Equal(new TcpHost("w1", 7422), Failover.SentOn(SentOnTo("w1:7422")));
        Assert.Equal(new TcpHost("::1", 7500), Failover.SentOn(SentOnTo("[::1]:7500")));
        foreach (string? none in new[] { "w1", ":7422", "w1:port", string.Empty, null })
        {
            Assert.Null(Failover.SentOn(SentOnTo(none)));
        }

        Assert.Null(Failover.SentOn(new TurborelException(-919, "08004", "refused") { Detail = "w1:7422" }));
    }

    /// <summary>
    /// A node that does not write the range sends the connection on, 08T03,
    /// to the writer its detail names, which is connected to at once; after
    /// three such sends a fourth 08T03 is a refusal like another, and the
    /// next host of the settings is tried, the fifth node never reached.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D36")]
    public async Task AnEighteenT03IsFollowedThreeTimes()
    {
        await using var fifth = FakeServer.Start(_ => Task.CompletedTask);
        FakeServer previous = fifth;
        var nodes = new List<FakeServer>();
        for (int node = 0; node < 4; node++)
        {
            int to = previous.Port;
            previous = FakeServer.Start(async peer =>
            {
                _ = await peer.ExpectAsync(RequestKinds.Hello);
                await peer.WriteAsync('E', Wire.Written(Refusal("08T03", $"127.0.0.1:{to}").Write));
                await peer.EndAsync();
            });
            nodes.Add(previous);
        }

        await using var next = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        try
        {
            NativeConnection connection = await Settings($"127.0.0.1:{nodes[^1].Port},127.0.0.1:{next.Port}", "2").ConnectAsync(TestContext.Current.CancellationToken);
            await connection.TerminateAsync(TestContext.Current.CancellationToken);
            foreach (FakeServer node in nodes)
            {
                await node.PlayedAsync();
            }

            await next.PlayedAsync();
        }
        finally
        {
            foreach (FakeServer node in nodes)
            {
                await node.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A refusal of 08T05, a node of several ranges with no default range
    /// and a connection naming no range and no database, is passed for the
    /// next host as any refusal is; the last host's is given as the server
    /// told it, its message naming the ranges the node serves.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D36")]
    public async Task AnEighteenT05PassesToTheNextHost()
    {
        await using var several = FakeServer.Start(async peer =>
        {
            _ = await peer.ExpectAsync(RequestKinds.Hello);
            await peer.WriteAsync('E', Wire.Written(Refusal("08T05", null).Write));
            await peer.EndAsync();
        });
        await using var next = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection connection = await Settings($"127.0.0.1:{several.Port},127.0.0.1:{next.Port}").ConnectAsync(TestContext.Current.CancellationToken);
        await connection.TerminateAsync(TestContext.Current.CancellationToken);
        await several.PlayedAsync();
        await next.PlayedAsync();

        await using var alone = FakeServer.Start(async peer =>
        {
            _ = await peer.ExpectAsync(RequestKinds.Hello);
            await peer.WriteAsync('E', Wire.Written(Refusal("08T05", null).Write));
            await peer.EndAsync();
        });
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => Settings($"127.0.0.1:{alone.Port}").ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(("08T05", -919, false, Ranges), (refused.SqlState, refused.SqlCode, refused.IsTransient, refused.Message));
    }

    /// <summary>08T04, no longer sent, has no meaning of its own: a host answering it is tried again in a later round, as any refusal is.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D36")]
    public async Task AnEighteenT04IsNoSpecialCase()
    {
        int tried = 0;
        await using var old = FakeServer.Start(async peer =>
        {
            _ = Interlocked.Increment(ref tried);
            _ = await peer.ExpectAsync(RequestKinds.Hello);
            await peer.WriteAsync('E', Wire.Written(Refusal("08T04", null).Write));
            await peer.EndAsync();
            (TcpClient client, FakeServer.Peer again) = await peer.AcceptAsync();
            using (client)
            {
                _ = Interlocked.Increment(ref tried);
                _ = await again.ExpectAsync(RequestKinds.Hello);
                await again.WriteAsync('E', Wire.Written(Refusal("08T04", null).Write));
                await again.EndAsync();
            }
        });
        await using var reopening = FakeServer.Start(async peer =>
        {
            _ = await peer.ExpectAsync(RequestKinds.Hello);
            await peer.WriteAsync('E', Replies.Error(-919, TurborelException.Reopening));
            await peer.EndAsync();
            (TcpClient client, FakeServer.Peer second) = await peer.AcceptAsync();
            using (client)
            {
                await second.LogInAsync();
                _ = await second.ExpectAsync(RequestKinds.Terminate);
                await second.EndAsync();
            }
        });
        NativeConnection connection = await Settings($"127.0.0.1:{old.Port},127.0.0.1:{reopening.Port}").ConnectAsync(TestContext.Current.CancellationToken);
        await connection.TerminateAsync(TestContext.Current.CancellationToken);
        await old.PlayedAsync();
        await reopening.PlayedAsync();
        Assert.Equal(2, Volatile.Read(ref tried));
    }

    // The message of an 08T05, naming the ranges the node serves.
    private const string Ranges = "the node serves ranges 1 and 2, and none is its default: name one, or a database";

    // An 08T03 of the detail address.
    private static TurborelException SentOnTo(string? address) => new(-919, TurborelException.RangeElsewhere, "sent on") { Detail = address };

    // A refusal of the server's, of SQLSTATE state and the detail address.
    private static Failure Refusal(string state, string? address) => new()
    {
        SqlCode = -919,
        SqlState = state,
        Message = state == "08T05" ? Ranges : "sent on",
        Diagnostics = address is null ? null : new Diagnostics { Detail = address },
    };

    private static ConnectionSettings Settings(string host, string? range = null, Dictionary<string, string>? env = null)
    {
        ConnectionOptions options = new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, host)
            .Set(ConnectionOptions.TlsMode, "disable").Set(ConnectionOptions.Passfile, "/nonexistent").Set(ConnectionOptions.ConnectTimeout, "5");
        if (range is not null)
        {
            options = options.Set(ConnectionOptions.Range, range);
        }

        return ConnectionSettings.ResolveIn(options, name => env?.GetValueOrDefault(name));
    }
}
