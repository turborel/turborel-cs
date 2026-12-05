// Connecting again to a server whose database is opened again in place
// (RULES.md D29) [CLIENT Several servers] [PROTOCOL Errors and notices]: a
// round of the hosts that kept none, one refusing with SQLSTATE 08T02, is
// made again after a wait, each wait twice the one before and at least as
// long as the round took, all within the connect timeout from the first
// round; with no connect timeout no round is made again, as
// turborel-client's failover/again.rs makes them.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Configuration;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Configuration;

/// <summary>Tests of connecting again while a database is opened again.</summary>
public sealed class ReopeningTests
{
    /// <summary>
    /// A round is made again only if a host refused for a reopen, by its
    /// SQLSTATE alone, and the wait ends within the connect timeout; never
    /// with no timeout, and never for another refusal. Each wait doubles, or
    /// is the round's time if that is longer, and is 1 ms at least, so a
    /// round measured as no time never makes the rounds spin.
    /// </summary>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D29")]
    public void ARoundRefusedForAReopenIsMadeAgainWithinTheTimeout()
    {
        var second = TimeSpan.FromSeconds(1);
        List<(string, TurborelException)> reopened = [Of("08004"), Of(TurborelException.Reopening)];
        Assert.True(Failover.Again(reopened, second, second, second * 3));
        Assert.False(Failover.Again(reopened, second * 2, second, second * 3));
        Assert.False(Failover.Again(reopened, TimeSpan.Zero, TimeSpan.Zero, null));
        foreach (string other in new[] { "08004", TurborelException.NotRetried, "08006" })
        {
            Assert.False(Failover.Again([Of(other)], TimeSpan.Zero, TimeSpan.Zero, second));
        }

        static TimeSpan Ms(int n) => TimeSpan.FromMilliseconds(n);
        Assert.Equal(Ms(3), Failover.Pause(TimeSpan.Zero, Ms(3)));
        Assert.Equal(Ms(6), Failover.Pause(Ms(3), Ms(1)));
        Assert.Equal(Ms(20), Failover.Pause(Ms(6), Ms(20)));
        Assert.Equal(TimeSpan.MaxValue, Failover.Pause(TimeSpan.MaxValue, Ms(1)));
        Assert.Equal((Ms(1), Ms(2), Ms(4)), (Failover.Pause(TimeSpan.Zero, TimeSpan.Zero), Failover.Pause(Ms(1), TimeSpan.Zero), Failover.Pause(Ms(2), TimeSpan.Zero)));
        Assert.True(Of(TurborelException.Reopening).Item2.IsTransient);
    }

    /// <summary>A server that refuses with 08T02 for two rounds, then takes the login, is connected to on the third.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[PROTOCOL Errors and notices]")]
    [Verifies("[DESIGN] D29")]
    public async Task RefusedTwiceThenTaken()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await RefuseAsync(peer);
            (System.Net.Sockets.TcpClient client, FakeServer.Peer second) = await peer.AcceptAsync();
            using (client)
            {
                await RefuseAsync(second);
            }

            (System.Net.Sockets.TcpClient last, FakeServer.Peer third) = await peer.AcceptAsync();
            using (last)
            {
                await third.LogInAsync();
                _ = await third.ExpectAsync(RequestKinds.Terminate);
                await third.EndAsync();
            }
        });
        NativeConnection connection = await Settings(server, "5").ConnectAsync(TestContext.Current.CancellationToken);
        await connection.TerminateAsync(TestContext.Current.CancellationToken);
        await server.PlayedAsync();
    }

    /// <summary>With no connect timeout, a refusal of 08T02 is given at once, no round made again.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D29")]
    public async Task NoTimeoutNoRoundAgain()
    {
        await using var server = FakeServer.Start(RefuseAsync);
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => Settings(server, "0").ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TurborelException.Reopening, refused.SqlState);
        await server.PlayedAsync();
    }

    /// <summary>A server that refuses with 08T02 past the connect timeout is given up within it, after more than one round, with its refusal.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D29")]
    public async Task RefusedPastTheTimeout()
    {
        int rounds = 0;
        await using var server = FakeServer.Start(async peer =>
        {
            _ = Interlocked.Increment(ref rounds);
            await RefuseAsync(peer);
            while (true)
            {
                (System.Net.Sockets.TcpClient client, FakeServer.Peer next) = await peer.AcceptAsync();
                using (client)
                {
                    _ = Interlocked.Increment(ref rounds);
                    await RefuseAsync(next);
                }
            }
        });
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => Settings(server, "1").ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TurborelException.Reopening, refused.SqlState);
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(3));
        Assert.True(Volatile.Read(ref rounds) > 1);
    }

    /// <summary>
    /// A login refused with 53100, the database waiting for room under its
    /// STORAGE.MAX_BYTES, makes no round again: a server alone is tried
    /// once, its refusal given whole, well within the connect timeout; with
    /// several hosts connecting passes to the next.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D29")]
    public async Task AFullStoreMakesNoRoundAgain()
    {
        int tried = 0;
        await using var full = FakeServer.Start(async peer =>
        {
            _ = Interlocked.Increment(ref tried);
            _ = await peer.ExpectAsync(RequestKinds.Hello);
            await peer.WriteAsync('E', Replies.Error(-918, "53100"));
            await peer.EndAsync();
        });
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => Settings(full, "5").ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(("53100", false), (refused.SqlState, refused.IsTransient));
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(2));
        await full.PlayedAsync();
        Assert.Equal(1, Volatile.Read(ref tried));
        Assert.False(Failover.Again([("a", refused)], TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromSeconds(5)));

        await using var refusing = FakeServer.Start(async peer =>
        {
            _ = await peer.ExpectAsync(RequestKinds.Hello);
            await peer.WriteAsync('E', Replies.Error(-918, "53100"));
            await peer.EndAsync();
        });
        await using var next = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        var both = ConnectionSettings.ResolveIn(
            new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, $"127.0.0.1:{refusing.Port},127.0.0.1:{next.Port}")
                .Set(ConnectionOptions.TlsMode, "disable").Set(ConnectionOptions.Passfile, "/nonexistent").Set(ConnectionOptions.ConnectTimeout, "5"),
            _ => null);
        NativeConnection connected = await both.ConnectAsync(TestContext.Current.CancellationToken);
        await connected.TerminateAsync(TestContext.Current.CancellationToken);
        await refusing.PlayedAsync();
        await next.PlayedAsync();
    }

    // A failure of SQLSTATE state, at an address.
    private static (string, TurborelException) Of(string state) => ("a", new TurborelException(-919, state, "refused"));

    // Refuses the login, as a server whose database is opened again does.
    private static async Task RefuseAsync(FakeServer.Peer peer)
    {
        _ = await peer.ExpectAsync(RequestKinds.Hello);
        await peer.WriteAsync('E', Replies.Error(-919, TurborelException.Reopening));
        await peer.EndAsync();
    }

    private static ConnectionSettings Settings(FakeServer server, string timeout) =>
        ConnectionSettings.ResolveIn(
            new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, $"127.0.0.1:{server.Port}").Set(ConnectionOptions.TlsMode, "disable")
                .Set(ConnectionOptions.Passfile, "/nonexistent").Set(ConnectionOptions.ConnectTimeout, timeout),
            _ => null);
}
