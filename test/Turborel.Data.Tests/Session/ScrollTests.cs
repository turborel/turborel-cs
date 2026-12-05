// Scrollable cursors over the protocol (RULES.md D31) [PROTOCOL Execute
// 'E'] [PROTOCOL Fetch 'F']: granted `scroll`, Execute carries tag 23 and a
// Fetch that moves other than NEXT tag 24, its orientation; a move off
// either end gives no row, the cursor open; tag 24 on a forward cursor
// fails with the server's 42000, the connection kept; without `scroll`
// neither tag is sent, a method needing it refused first. The cursor's
// moves among rows held follow SQL's FETCH.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of scrollable cursors.</summary>
public sealed class ScrollTests
{
    // The rows the fake server sends for each Fetch: LAST, ABSOLUTE -2,
    // RELATIVE 5, off the end, then NEXT.
    private static readonly int[] Moved = [9, 8, 0, 2];

    private static readonly ConnectOptions Quick = new() { Timeouts = new Timeouts(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)) };

    /// <summary>
    /// Granted <c>scroll</c>, an Execute opening a cursor scrollable ends with
    /// tag 23; a Fetch moving LAST, ABSOLUTE -2 and RELATIVE 5 ends with tag
    /// 24 and its orientation, a NEXT with neither; a move off the end gives
    /// no row, the Complete of no data read, and the cursor still moves; tag
    /// 24 on a cursor the server says is not scrollable fails with 42000, the
    /// connection kept.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Execute 'E']")]
    [Verifies("[PROTOCOL Fetch 'F']")]
    [Verifies("[PROTOCOL The tail]")]
    [Verifies("[PROTOCOL Capabilities]")]
    [Verifies("[DESIGN] D31")]
    public async Task AScrollableCursorMovesByEachOrientation()
    {
        var sent = new List<byte[]>();
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync(Capabilities.Scroll);
            _ = await peer.ExpectAsync(RequestKinds.Prepare);
            await peer.WriteAsync('P', Replies.Prepared(0, [], Replies.Integer));
            sent.Add(await peer.ExpectAsync(RequestKinds.Execute));
            await peer.WriteAsync('B', Replies.Rows(1));
            await peer.WriteAsync('S', []);
            foreach (int row in Moved)
            {
                sent.Add(await peer.ExpectAsync(RequestKinds.Fetch));
                await (row == 0
                    ? peer.WriteAsync('K', Replies.Complete(100, "02000", active: true))
                    : WriteRowAsync(peer, row));
            }

            sent.Add(await peer.ExpectAsync(RequestKinds.Fetch));
            await peer.WriteAsync('E', Replies.Error(-104, "42000", active: true));
        });
        await using NativeConnection c = await ConnectAsync(server);
        Assert.True(c.Has(Capabilities.Scroll));
        PreparedStatement all = await c.PrepareAsync("SELECT N FROM T ORDER BY N", TestContext.Current.CancellationToken);

        Batch first = await c.OpenScrollableAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["1"], first.Rows.Select(r => r[0]?.ToString()));
        Assert.True(first.More);
        Assert.Null(first.Completion);
        Assert.Equal(["9"], (await c.FetchScrolledAsync(all, Orientation.Last, 1, cancellationToken: TestContext.Current.CancellationToken)).Rows.Select(r => r[0]?.ToString()));
        Assert.Equal(["8"], (await c.FetchScrolledAsync(all, Orientation.Absolute(-2), 1, cancellationToken: TestContext.Current.CancellationToken)).Rows.Select(r => r[0]?.ToString()));
        Batch off = await c.FetchScrolledAsync(all, Orientation.Relative(5), 1, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal((0, false, "02000"), (off.Rows.Count, off.More, off.Completion?.SqlState));
        Assert.Equal(["2"], (await c.FetchScrolledAsync(all, Orientation.Next, 1, cancellationToken: TestContext.Current.CancellationToken)).Rows.Select(r => r[0]?.ToString()));
        TurborelException forward = await Assert.ThrowsAsync<TurborelException>(() => c.FetchScrolledAsync(all, Orientation.Prior, 1, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(("42000", false), (forward.SqlState, c.IsLost));
        await server.PlayedAsync();

        Assert.Equal(TailTags.Scroll, sent[0][^1]);
        Assert.Equal([TailTags.Orientation, 3], sent[1][^2..]);
        Assert.Equal([TailTags.Orientation, 4, .. BitConverter.GetBytes(-2L)], sent[2][^10..]);
        Assert.Equal([TailTags.Orientation, 5, .. BitConverter.GetBytes(5L)], sent[3][^10..]);
        Assert.Equal(8, sent[4].Length);
        Assert.Equal([TailTags.Orientation, 1], sent[5][^2..]);
    }

    /// <summary>Without <c>scroll</c>, opening a cursor scrollable or moving one other than NEXT is refused before anything is sent, the connection kept; a NEXT fetch is sent as before.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Capabilities]")]
    [Verifies("[PROTOCOL Fetch 'F']")]
    public async Task WithoutScrollNoTagIsSent()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Prepare);
            await peer.WriteAsync('P', Replies.Prepared(0, [], Replies.Integer));
            Assert.Equal(8, (await peer.ExpectAsync(RequestKinds.Fetch)).Length);
            await peer.WriteAsync('K', Replies.Complete(100, "02000"));
        });
        await using NativeConnection c = await ConnectAsync(server);
        PreparedStatement all = await c.PrepareAsync("SELECT N FROM T", TestContext.Current.CancellationToken);

        TurborelException open = await Assert.ThrowsAsync<TurborelException>(() => c.OpenScrollableAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken));
        TurborelException move = await Assert.ThrowsAsync<TurborelException>(() => c.FetchScrolledAsync(all, Orientation.First, 1, cancellationToken: TestContext.Current.CancellationToken));
        Assert.All([open, move], refused => Assert.Contains("did not grant scroll", refused.Message, StringComparison.Ordinal));
        Assert.False(c.IsLost);
        Assert.Empty((await c.FetchScrolledAsync(all, Orientation.Next, 1, cancellationToken: TestContext.Current.CancellationToken)).Rows);
        await server.PlayedAsync();
    }

    /// <summary>
    /// Among rows held, a cursor moves as SQL's FETCH moves a scrollable one:
    /// each orientation reaches its row, and a move that reaches none leaves
    /// the cursor before the first row or after the last, as its direction
    /// says, RELATIVE 0 where it is.
    /// </summary>
    /// <param name="place">Where the cursor is, 0 before the first of 5 rows, 6 after the last.</param>
    /// <param name="kind">The move's kind.</param>
    /// <param name="offset">Its J.</param>
    /// <param name="reached">Where it is then.</param>
    [Theory]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[DESIGN] D31")]
    [InlineData(0, OrientationKind.Next, 0, 1)]
    [InlineData(5, OrientationKind.Next, 0, 6)]
    [InlineData(6, OrientationKind.Next, 0, 6)]
    [InlineData(1, OrientationKind.Prior, 0, 0)]
    [InlineData(6, OrientationKind.Prior, 0, 5)]
    [InlineData(3, OrientationKind.First, 0, 1)]
    [InlineData(3, OrientationKind.Last, 0, 5)]
    [InlineData(0, OrientationKind.Absolute, 2, 2)]
    [InlineData(0, OrientationKind.Absolute, -2, 4)]
    [InlineData(0, OrientationKind.Absolute, 9, 6)]
    [InlineData(4, OrientationKind.Absolute, -9, 0)]
    [InlineData(4, OrientationKind.Absolute, 0, 0)]
    [InlineData(2, OrientationKind.Relative, 2, 4)]
    [InlineData(2, OrientationKind.Relative, -2, 0)]
    [InlineData(2, OrientationKind.Relative, 9, 6)]
    [InlineData(6, OrientationKind.Relative, 0, 6)]
    public void HeldRowsMoveAsFetchMoves(long place, OrientationKind kind, long offset, long reached) =>
        Assert.Equal(reached, TurborelScrollableCursor.Placed(place, 5, new Orientation(kind, offset)));

    /// <summary>Of no rows, FIRST and LAST reach none.</summary>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    public void NoRowsReachNone()
    {
        Assert.Equal(0, TurborelScrollableCursor.Placed(0, 0, Orientation.First));
        Assert.Equal(1, TurborelScrollableCursor.Placed(0, 0, Orientation.Last));
        Assert.Equal(1, TurborelScrollableCursor.Placed(0, 0, Orientation.Next));
    }

    private static async Task WriteRowAsync(FakeServer.Peer peer, int row)
    {
        await peer.WriteAsync('B', Replies.Rows(row));
        await peer.WriteAsync('S', []);
    }

    private static Task<NativeConnection> ConnectAsync(FakeServer server) =>
        NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", server.Port), "ann", new TrustMechanism(), Quick, TestContext.Current.CancellationToken);
}
