// A command's scrollable cursor (RULES.md D31) [CLIENT Prepared
// statements]: granted `scroll`, it opens the server's cursor, before its
// first row until it moves, a move counted from where it is sent from
// before the first row, and closes and destroys its statement as it is
// disposed; without `scroll` it reads the rows whole and moves among them.

using System.Collections.Generic;
using System.Threading.Tasks;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Ado;

/// <summary>Tests of <see cref="TurborelScrollableCursor"/>.</summary>
public sealed class ScrollableCursorTests
{
    /// <summary>
    /// Granted <c>scroll</c>, the cursor opens the server's, holding its first
    /// row: NEXT gives it with nothing sent; a PRIOR or RELATIVE before any
    /// move is sent as ABSOLUTE from before the first row; disposing closes
    /// the cursor, then destroys the statement.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[PROTOCOL Fetch 'F']")]
    [Verifies("[DESIGN] D31")]
    public async Task TheServersCursorMoves()
    {
        var fetches = new List<byte[]>();
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync(Capabilities.Scroll);
            for (int opened = 0; opened < 2; opened++)
            {
                _ = await peer.ExpectAsync(RequestKinds.Prepare);
                await peer.WriteAsync('P', Replies.Prepared((uint)opened, [], Replies.Integer));
                _ = await peer.ExpectAsync(RequestKinds.Execute);
                await peer.WriteAsync('B', Replies.Rows(1));
                await peer.WriteAsync('S', []);
                fetches.Add(await peer.ExpectAsync(RequestKinds.Fetch));
                await (opened == 0 ? peer.WriteAsync('K', Replies.Complete(100, "02000", active: true)) : WriteRowAsync(peer, 3));
                fetches.Add(await peer.ExpectAsync(RequestKinds.Fetch));
                await WriteRowAsync(peer, 2);
                _ = await peer.ExpectAsync(RequestKinds.Close);
                await peer.WriteAsync('K', Replies.Complete(active: true));
                _ = await peer.ExpectAsync(RequestKinds.Deallocate);
                await peer.WriteAsync('K', Replies.Complete(active: true));
            }
        });
        await using var connection = new TurborelConnection(AdoServer.Of(server.Port));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using TurborelCommand command = connection.CreateCommand();
        command.CommandText = "SELECT N FROM T ORDER BY N";

        await using (TurborelScrollableCursor cursor = await command.ExecuteScrollableAsync(TestContext.Current.CancellationToken))
        {
            Assert.True(cursor.IsServerCursor);
            Assert.Equal(Replies.Integer, Assert.Single(cursor.Columns));
            Assert.Null(await cursor.PriorAsync(TestContext.Current.CancellationToken));
            Assert.Equal("2", (await cursor.AbsoluteAsync(2, TestContext.Current.CancellationToken))![0]?.ToString());
        }

        await using (TurborelScrollableCursor cursor = await command.ExecuteScrollableAsync(TestContext.Current.CancellationToken))
        {
            Assert.Equal("3", (await cursor.RelativeAsync(3, TestContext.Current.CancellationToken))![0]?.ToString());
            Assert.Equal("2", (await cursor.PriorAsync(TestContext.Current.CancellationToken))![0]?.ToString());
        }

        await server.PlayedAsync();
        Assert.Equal([TailTags.Orientation, 4, 0, 0, 0, 0, 0, 0, 0, 0], fetches[0][^10..]);
        Assert.Equal([TailTags.Orientation, 4, 2, 0, 0, 0, 0, 0, 0, 0], fetches[1][^10..]);
        Assert.Equal([TailTags.Orientation, 4, 3, 0, 0, 0, 0, 0, 0, 0], fetches[2][^10..]);
        Assert.Equal([TailTags.Orientation, 1], fetches[3][^2..]);
    }

    /// <summary>
    /// A move the server refuses leaves the cursor where it was: before its
    /// first row, so the next move counted from where it is is still sent
    /// from there, and the connection is kept.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[PROTOCOL Fetch 'F']")]
    public async Task ARefusedMoveLeavesTheCursorWhereItWas()
    {
        byte[]? second = null;
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync(Capabilities.Scroll);
            _ = await peer.ExpectAsync(RequestKinds.Prepare);
            await peer.WriteAsync('P', Replies.Prepared(0, [], Replies.Integer));
            _ = await peer.ExpectAsync(RequestKinds.Execute);
            await WriteRowAsync(peer, 1);
            _ = await peer.ExpectAsync(RequestKinds.Fetch);
            await peer.WriteAsync('E', Replies.Error(-103, "42000", active: true));
            second = await peer.ExpectAsync(RequestKinds.Fetch);
            await WriteRowAsync(peer, 2);
            _ = await peer.ExpectAsync(RequestKinds.Close);
            await peer.WriteAsync('K', Replies.Complete(active: true));
            _ = await peer.ExpectAsync(RequestKinds.Deallocate);
            await peer.WriteAsync('K', Replies.Complete(active: true));
        });
        await using var connection = new TurborelConnection(AdoServer.Of(server.Port));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using TurborelCommand command = connection.CreateCommand();
        command.CommandText = "SELECT N FROM T ORDER BY N";
        await using (TurborelScrollableCursor cursor = await command.ExecuteScrollableAsync(TestContext.Current.CancellationToken))
        {
            Assert.Equal("42000", (await Assert.ThrowsAsync<TurborelException>(() => cursor.LastAsync(TestContext.Current.CancellationToken))).SqlState);
            Assert.Equal("2", (await cursor.RelativeAsync(2, TestContext.Current.CancellationToken))![0]?.ToString());
        }

        await server.PlayedAsync();
        Assert.Equal([TailTags.Orientation, 4, 2, 0, 0, 0, 0, 0, 0, 0], second![^10..]);
    }

    /// <summary>Granted <c>scroll</c>, NEXT first gives the row the cursor opened with, nothing sent.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    public async Task NextFirstGivesTheRowItOpenedWith()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync(Capabilities.Scroll);
            _ = await peer.ExpectAsync(RequestKinds.Prepare);
            await peer.WriteAsync('P', Replies.Prepared(0, [], Replies.Integer));
            _ = await peer.ExpectAsync(RequestKinds.Execute);
            await peer.WriteAsync('B', Replies.Rows(1));
            await peer.WriteAsync('S', []);
            Assert.Equal(8, (await peer.ExpectAsync(RequestKinds.Fetch)).Length);
            await WriteRowAsync(peer, 2);
            _ = await peer.ExpectAsync(RequestKinds.Close);
            await peer.WriteAsync('K', Replies.Complete(active: true));
            _ = await peer.ExpectAsync(RequestKinds.Deallocate);
            await peer.WriteAsync('K', Replies.Complete(active: true));
        });
        await using var connection = new TurborelConnection(AdoServer.Of(server.Port));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using TurborelCommand command = connection.CreateCommand();
        command.CommandText = "SELECT N FROM T ORDER BY N";
        TurborelScrollableCursor cursor = await command.ExecuteScrollableAsync(TestContext.Current.CancellationToken);
        Assert.Equal("1", (await cursor.NextAsync(TestContext.Current.CancellationToken))![0]?.ToString());
        Assert.Equal("2", (await cursor.NextAsync(TestContext.Current.CancellationToken))![0]?.ToString());
        await cursor.DisposeAsync();
        await cursor.DisposeAsync();
        Assert.Equal("TB910", (await Assert.ThrowsAsync<TurborelException>(() => cursor.FirstAsync(TestContext.Current.CancellationToken))).SqlState);
        await server.PlayedAsync();
    }

    /// <summary>
    /// Without <c>scroll</c>, the cursor reads the rows whole and moves among
    /// them, each orientation reaching its row and a move off either end
    /// none; disposing destroys the statement alone. A statement that is no
    /// query is refused, its statement destroyed.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[DESIGN] D31")]
    public async Task WithoutScrollTheRowsAreHeld()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            await ServeHeldAsync(peer, 0);
            _ = await peer.ExpectAsync(RequestKinds.Prepare);
            await peer.WriteAsync('P', Replies.Prepared(1, []));
            _ = await peer.ExpectAsync(RequestKinds.Deallocate);
            await peer.WriteAsync('K', Replies.Complete());
        });
        await using var connection = new TurborelConnection(AdoServer.Of(server.Port));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using TurborelCommand command = connection.CreateCommand();
        command.CommandText = "SELECT N FROM T ORDER BY N";
        await using (TurborelScrollableCursor cursor = await command.ExecuteScrollableAsync(TestContext.Current.CancellationToken))
        {
            Assert.False(cursor.IsServerCursor);
            string?[] moved =
            [
                (await cursor.LastAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
                (await cursor.NextAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
                (await cursor.PriorAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
                (await cursor.AbsoluteAsync(-3, TestContext.Current.CancellationToken))?[0]?.ToString(),
                (await cursor.RelativeAsync(1, TestContext.Current.CancellationToken))?[0]?.ToString(),
                (await cursor.FirstAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
                (await cursor.PriorAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
            ];
            Assert.Equal(Moved, moved);
        }

        command.CommandText = "DELETE FROM T";
        Assert.Equal("TB910", (await Assert.ThrowsAsync<TurborelException>(() => command.ExecuteScrollableAsync(TestContext.Current.CancellationToken))).SqlState);
        await server.PlayedAsync();
    }

    /// <summary>The synchronous forms ADO.NET gives move the cursor as the async ones do, and dispose it.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1849:Call async methods when in an async method",
        Justification = "The standard API's synchronous members are tested beside its async ones (RULES.md D15).")]
    public async Task TheSynchronousFormsMoveAlike()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            await ServeHeldAsync(peer, 0);
        });
        await using var connection = new TurborelConnection(AdoServer.Of(server.Port));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using TurborelCommand command = connection.CreateCommand();
        command.CommandText = "SELECT N FROM T ORDER BY N";
        using (TurborelScrollableCursor cursor = command.ExecuteScrollable())
        {
            string?[] moved =
            [
                cursor.Last()?[0]?.ToString(), cursor.Next()?[0]?.ToString(), cursor.Prior()?[0]?.ToString(),
                cursor.Absolute(-3)?[0]?.ToString(), cursor.Relative(1)?[0]?.ToString(), cursor.First()?[0]?.ToString(),
                cursor.Move(Orientation.Prior)?[0]?.ToString(),
            ];
            Assert.Equal(Moved, moved);
        }

        await server.PlayedAsync();
    }

    // The rows each test's moves reach: LAST, NEXT, PRIOR, ABSOLUTE -3,
    // RELATIVE 1, FIRST, PRIOR, over rows 1 to 3.
    private static readonly string?[] Moved = ["3", null, "3", "1", "2", "1", null];

    // A server granting no scroll: a query of rows 1 to 3 prepared,
    // executed whole, then destroyed.
    private static async Task ServeHeldAsync(FakeServer.Peer peer, uint statement)
    {
        _ = await peer.ExpectAsync(RequestKinds.Prepare);
        await peer.WriteAsync('P', Replies.Prepared(statement, [], Replies.Integer));
        _ = await peer.ExpectAsync(RequestKinds.Execute);
        await peer.WriteAsync('B', Replies.Rows(1, 2, 3));
        await peer.WriteAsync('K', Replies.Complete());
        _ = await peer.ExpectAsync(RequestKinds.Deallocate);
        await peer.WriteAsync('K', Replies.Complete());
    }

    private static async Task WriteRowAsync(FakeServer.Peer peer, int row)
    {
        await peer.WriteAsync('B', Replies.Rows(row));
        await peer.WriteAsync('S', []);
    }
}
