// A connection's end (RULES.md D25) [CLIENT Connecting] [PROTOCOL
// Terminate 'X']: closed or disposed, a transaction open is rolled back
// before Terminate, whatever SESSION.COMMIT_AT_END says, a copy under way
// abandoned first, and a ROLLBACK that fails on a working connection
// fails the close; an explicit Terminate leaves the transaction to
// SESSION.COMMIT_AT_END.

using System;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of how a connection ends.</summary>
public sealed class CloseTests
{
    private static readonly ConnectOptions Quick = new() { Timeouts = new Timeouts(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)) };

    /// <summary>Disposed with a transaction open, a connection sends ROLLBACK, then Terminate; one with a copy under way abandons it first.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Connecting]")]
    [Verifies("[PROTOCOL Terminate 'X']")]
    [Verifies("[DESIGN] D25")]
    public async Task AnOpenTransactionIsRolledBackBeforeTerminate()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync(Capabilities.Copy);
            Assert.Equal(Query("INSERT INTO T VALUES (1)"), await peer.ExpectAsync(RequestKinds.Query));
            await peer.WriteAsync('K', Replies.Complete(active: true));
            _ = await peer.ExpectAsync(RequestKinds.CopyIn);
            Assert.Equal([1], await peer.ExpectAsync(RequestKinds.CopyEnd));
            await peer.WriteAsync('K', Replies.Complete(active: true));
            Assert.Equal(Query("ROLLBACK"), await peer.ExpectAsync(RequestKinds.Query));
            await peer.WriteAsync('K', Replies.Complete());
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection c = await ConnectAsync(server);
        _ = await c.QueryAsync("INSERT INTO T VALUES (1)", TestContext.Current.CancellationToken);
        _ = await c.CopyInAsync("T", [], TestContext.Current.CancellationToken);
        await c.DisposeAsync();
        Assert.True(c.IsLost);
        await server.PlayedAsync();
    }

    /// <summary>A ROLLBACK refused on a working connection fails CloseAsync, nothing ended; a dispose after ends it all the same.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Connecting]")]
    [Verifies("[DESIGN] D25")]
    public async Task ARefusedRollbackEndsNothing()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('K', Replies.Complete(active: true));
            Assert.Equal(Query("ROLLBACK"), await peer.ExpectAsync(RequestKinds.Query));
            await peer.WriteAsync('E', Replies.Error(-901, "25000", active: false));
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection c = await ConnectAsync(server);
        _ = await c.QueryAsync("VALUES 1", TestContext.Current.CancellationToken);
        Assert.Equal("25000", (await Assert.ThrowsAsync<TurborelException>(() => c.CloseAsync(TestContext.Current.CancellationToken))).SqlState);
        Assert.False(c.IsLost);
        await c.DisposeAsync();
        await server.PlayedAsync();
    }

    /// <summary>An explicit Terminate with a transaction open sends Terminate alone, leaving the transaction to SESSION.COMMIT_AT_END.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Terminate 'X']")]
    [Verifies("[CLIENT Connecting]")]
    public async Task TerminateLeavesTheTransactionToTheSession()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('K', Replies.Complete(active: true));
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection c = await ConnectAsync(server);
        _ = await c.QueryAsync("INSERT INTO T VALUES (1)", TestContext.Current.CancellationToken);
        await c.TerminateAsync(TestContext.Current.CancellationToken);
        Assert.True(c.IsLost);
        await server.PlayedAsync();
    }

    // A Query's body, of no attributes, ending no transaction.
    private static byte[] Query(string sql) => Wire.Encode(new Request.Query(sql, Ends: false, []))[5..];

    private static Task<NativeConnection> ConnectAsync(FakeServer server) =>
        NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", server.Port), "ann", new TrustMechanism(), Quick, TestContext.Current.CancellationToken);
}
