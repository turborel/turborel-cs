// What the server's failures of each class leave (RULES.md D32) [PROTOCOL
// Errors and notices]: class 40 the transaction ended, whatever its flag
// says, the connection kept; TB911 the transaction going on; TB918, the
// server's TB910, TB912, TB914, TB915 and TB916, and class 25 given whole,
// the connection kept, the transaction as the flag says; TBS01 and TBR04
// the connection lost and its stream closed at once, the server serving
// nothing more; a statement's class 28 of another SQLCODE than -919, as
// 28T02 and SET SESSION AUTHORIZATION's 28000, the connection kept. None
// is sent again.

using System;
using System.IO;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of what each class of the server's failures leaves.</summary>
public sealed class ErrorClassTests
{
    private static readonly ConnectOptions Quick = new() { Timeouts = new Timeouts(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)) };

    // Each failure the server sends, its SQLCODE, whether it says the
    // transaction is active, and what the connection holds after.
    private static readonly (string State, int Code, bool Active, bool InTransaction)[] Kept =
    [
        ("40001", -913, true, false),
        ("40002", -913, false, false),
        ("TB911", -911, true, true),
        ("TB918", -918, false, false),
        ("TB910", -910, true, true),
        ("TB912", -912, false, false),
        ("TB914", -914, false, false),
        ("TB915", -915, false, false),
        ("TB916", -916, false, false),
        ("25001", -901, true, true),
        ("25006", -901, false, false),

        // A backup's refusal of a change: SQLCODE -917, as TBS01 and TBR04,
        // but a healthy server, told by its SQLSTATE alone.
        ("25000", -917, true, true),

        // A statement's class 28 has another SQLCODE than -919 and leaves
        // the connection: a compute node's certificate bound to other
        // ranges, and SET SESSION AUTHORIZATION refused.
        ("28T02", -104, true, true),
        ("28000", -104, true, true),

        // A transaction over ranges whose branch would change definitions
        // and rows: an invalid transaction state, the connection kept.
        ("25007", -900, true, true),
    ];

    /// <summary>
    /// Each failure of classes 40, 25 and TB but TBS01 and TBR04 is given
    /// whole, its SQLCODE and SQLSTATE as sent, the connection kept: class 40
    /// ends the transaction though the flag says active, the others leave it
    /// as the flag says; each statement is sent once.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Errors and notices]")]
    [Verifies("[PROTOCOL Error 'E']")]
    [Verifies("[DESIGN] D32")]
    [Verifies("[DESIGN] D35")]
    public async Task FailuresButGoneOnesKeepTheConnection()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            foreach ((string state, int code, bool active, _) in Kept)
            {
                _ = await peer.ExpectAsync(RequestKinds.Query);
                await peer.WriteAsync('E', Replies.Error(code, state, active));
            }

            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection c = await ConnectAsync(server);
        bool gone = false;
        c.Gone = () => gone = true;
        foreach ((string state, int code, _, bool inTransaction) in Kept)
        {
            TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("UPDATE T SET N = 1", TestContext.Current.CancellationToken));
            Assert.Equal((code, state, false, inTransaction, false, false), (failed.SqlCode, failed.SqlState, failed.IsTransient, c.InTransaction, c.IsLost, gone));
        }

        await c.TerminateAsync(TestContext.Current.CancellationToken);
        await server.PlayedAsync();
    }

    /// <summary>
    /// TBS01 and TBR04 lose the connection: the failure given whole, not
    /// transient, the stream closed at once though the server keeps it, and
    /// nothing more sent, the next call failing with it.
    /// </summary>
    /// <param name="state">The SQLSTATE.</param>
    /// <returns>The task.</returns>
    [Theory]
    [Verifies("[PROTOCOL Errors and notices]")]
    [Verifies("[DESIGN] D32")]
    [InlineData("TBS01")]
    [InlineData("TBR04")]
    public async Task AGoneServerLosesTheConnection(string state)
    {
        byte[]? after = null;
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('E', Replies.Error(-917, state, active: true));

            // The server keeps the connection; it reads what the client still
            // sends until the client closes.
            using var rest = new MemoryStream();
            await peer.Stream.CopyToAsync(rest);
            after = rest.ToArray();
        });
        NativeConnection c = await ConnectAsync(server);
        bool gone = false;
        c.Gone = () => gone = true;

        TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("SELECT 1", TestContext.Current.CancellationToken));
        Assert.Equal((-917, state, false, true, true), (failed.SqlCode, failed.SqlState, failed.IsTransient, c.IsLost, gone));
        Assert.Equal(state, (await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("SELECT 1", TestContext.Current.CancellationToken))).SqlState);
        await c.DisposeAsync();
        await server.PlayedAsync();
        Assert.Empty(after!);
    }

    /// <summary>
    /// 28000 of SQLCODE -919 mid-session, a user dropped, loses the
    /// connection, the server closing it, its stream read to its end; 28T02,
    /// of SQLCODE -104, keeps it (RULES.md D35).
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Errors and notices]")]
    [Verifies("[PROTOCOL Error 'E']")]
    [Verifies("[DESIGN] D35")]
    public async Task ADroppedUserLosesTheConnectionMidSession()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('E', Replies.Error(-104, "28T02", active: false));
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('E', Replies.Error(-919, "28000", active: false));
        });
        NativeConnection c = await ConnectAsync(server);
        Assert.Equal("28T02", (await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("SELECT 1", TestContext.Current.CancellationToken))).SqlState);
        Assert.False(c.IsLost);
        Assert.Equal("28000", (await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("SELECT 1", TestContext.Current.CancellationToken))).SqlState);
        Assert.True(c.IsLost);
        Assert.Equal("28000", (await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("SELECT 1", TestContext.Current.CancellationToken))).SqlState);
        await c.DisposeAsync();
        await server.PlayedAsync();
    }

    private static Task<NativeConnection> ConnectAsync(FakeServer server) =>
        NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", server.Port), "ann", new TrustMechanism(), Quick, TestContext.Current.CancellationToken);
}
