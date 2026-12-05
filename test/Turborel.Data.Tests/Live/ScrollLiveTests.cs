// Scrollable cursors against a real turboreld (RULES.md R-TEST-8, D31)
// [PROTOCOL Execute 'E'] [PROTOCOL Fetch 'F'] [CLIENT Prepared
// statements]: a cursor opened scrollable moves by each orientation, the
// row moved to sent first; a move off either end gives none, the cursor
// left there and open, of no data, by the largest offsets too; a forward
// cursor refuses an orientation, 42000, and stays where it was; under
// autocommit with fetch-ends, the transaction ends at the cursor's close
// alone; and the ADO.NET cursor moves the server's.

using System.Linq;
using System.Threading.Tasks;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Live;

/// <summary>Live tests of scrollable cursors.</summary>
/// <param name="server">The live server.</param>
public sealed class ScrollLiveTests(LiveServer server)
{
    /// <summary>
    /// A cursor opened scrollable sends its first row, and moves LAST, PRIOR,
    /// FIRST, ABSOLUTE -2, RELATIVE -2, the row moved to first, then each
    /// after it; ABSOLUTE 9 finds none, of no data, and PRIOR from there
    /// reaches the last row, the cursor open past its end; a Fetch's
    /// Complete counts its own rows.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Execute 'E']")]
    [Verifies("[PROTOCOL Fetch 'F']")]
    [Verifies("[PROTOCOL Capabilities]")]
    [Verifies("[DESIGN] D31")]
    public async Task EachOrientationMovesTheCursor()
    {
        server.Require();
        await using NativeConnection c = await Live.ConnectAsync();
        Assert.True(c.Has(Capabilities.Scroll));
        string t = await FiveRowsAsync(c);
        PreparedStatement all = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N", TestContext.Current.CancellationToken);

        Batch first = await c.OpenScrollableAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["1"], Texts(first));
        Assert.True(first.More);
        Assert.Equal(["5"], Texts(await MoveAsync(c, all, Orientation.Last)));
        Assert.Equal(["4"], Texts(await MoveAsync(c, all, Orientation.Prior)));
        Assert.Equal(["1"], Texts(await MoveAsync(c, all, Orientation.First)));
        Assert.Equal(["4"], Texts(await MoveAsync(c, all, Orientation.Absolute(-2))));
        Assert.Equal(["2"], Texts(await MoveAsync(c, all, Orientation.Relative(-2))));
        Assert.Equal(["3"], Texts(await MoveAsync(c, all, Orientation.Next)));

        Batch none = await MoveAsync(c, all, Orientation.Absolute(9));
        Assert.Equal((0, false, "02000"), (none.Rows.Count, none.More, none.Completion?.SqlState));
        Assert.Equal(["5"], Texts(await MoveAsync(c, all, Orientation.Prior)));
        Batch two = await c.FetchScrolledAsync(all, Orientation.Absolute(4), 0, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["4", "5"], Texts(two));
        Assert.Equal(2UL, c.RowsAffected);
        await c.CloseCursorAsync(all, cancellationToken: TestContext.Current.CancellationToken);
        _ = await c.DoneAsync("ROLLBACK");
    }

    /// <summary>
    /// A forward cursor refuses a move by an orientation, SQLCODE -103 and
    /// SQLSTATE 42000, and stays where it was, its next row read as before;
    /// a move past either end by the largest offsets finds no row, of no
    /// data, the scrollable cursor still open.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Fetch 'F']")]
    [Verifies("[DESIGN] D31")]
    public async Task AForwardCursorRefusesAMove()
    {
        server.Require();
        await using NativeConnection c = await Live.ConnectAsync();
        string t = await FiveRowsAsync(c);
        PreparedStatement scrolled = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N", TestContext.Current.CancellationToken);
        _ = await c.OpenScrollableAsync(scrolled, [], 1, cancellationToken: TestContext.Current.CancellationToken);
        foreach (Orientation far in new[] { Orientation.Relative(long.MaxValue), Orientation.Absolute(long.MinValue) })
        {
            Assert.Equal("02000", (await MoveAsync(c, scrolled, far)).Completion?.SqlState);
        }

        Assert.Equal(["2"], Texts(await MoveAsync(c, scrolled, Orientation.Absolute(2))));
        await c.CloseCursorAsync(scrolled, cancellationToken: TestContext.Current.CancellationToken);

        PreparedStatement all = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N", TestContext.Current.CancellationToken);
        _ = await c.OpenCursorAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken);
        TurborelException forward = await Assert.ThrowsAsync<TurborelException>(() => MoveAsync(c, all, Orientation.First));
        Assert.Equal((-103, "42000", false), (forward.SqlCode, forward.SqlState, c.IsLost));
        Assert.Equal(["2"], Texts(await c.FetchAsync(all, 1, cancellationToken: TestContext.Current.CancellationToken)));
        await c.CloseCursorAsync(all, cancellationToken: TestContext.Current.CancellationToken);
        _ = await c.DoneAsync("ROLLBACK");
    }

    /// <summary>Under autocommit with <c>fetch-ends</c>, a scrollable cursor's transaction outlasts its last row and ends at its close alone.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Execute 'E']")]
    public async Task UnderAutocommitTheCloseEndsTheTransaction()
    {
        server.Require();
        await using NativeConnection c = await Live.ConnectAsync();
        c.Autocommit = true;
        string t = await FiveRowsAsync(c);
        PreparedStatement all = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N", TestContext.Current.CancellationToken);
        _ = await c.OpenScrollableAsync(all, [], 0, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(c.InTransaction);
        Assert.Equal(["1"], Texts(await MoveAsync(c, all, Orientation.First)));
        await c.CloseCursorAsync(all, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(c.InTransaction);
        _ = await c.DoneAsync($"DROP TABLE {t} RESTRICT");
    }

    /// <summary>The ADO.NET cursor moves the server's: before its first row until it moves, each orientation giving its row, a move off either end none.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[DESIGN] D31")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The statement's text is the test's own, of a table name the test makes.")]
    public async Task TheAdoCursorMovesTheServers()
    {
        server.Require();
        await using var connection = new TurborelConnection($"host=127.0.0.1:{LiveServer.Port};user=ann;tls_mode=disable;passfile=/nonexistent;pooling=false");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        string t = Live.Table("SCROLLED");
        await using (TurborelCommand make = connection.CreateCommand())
        {
            make.CommandText = $"CREATE TABLE {t} (N INTEGER)";
            _ = await make.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            make.CommandText = $"INSERT INTO {t} VALUES (1), (2), (3), (4), (5)";
            _ = await make.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using TurborelCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT N FROM {t} WHERE N > ? ORDER BY N";
        _ = command.Parameters.AddWithValue("low", 0);
        await using TurborelScrollableCursor cursor = await command.ExecuteScrollableAsync(TestContext.Current.CancellationToken);
        Assert.True(cursor.IsServerCursor);
        string?[] moved =
        [
            (await cursor.RelativeAsync(2, TestContext.Current.CancellationToken))?[0]?.ToString(),
            (await cursor.LastAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
            (await cursor.NextAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
            (await cursor.PriorAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
            (await cursor.AbsoluteAsync(-5, TestContext.Current.CancellationToken))?[0]?.ToString(),
            (await cursor.PriorAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
            (await cursor.FirstAsync(TestContext.Current.CancellationToken))?[0]?.ToString(),
        ];
        Assert.Equal(["2", "5", null, "5", "1", null, "1"], moved);
    }

    /// <summary>
    /// A scrollable cursor's statement runs again after COMMIT or ROLLBACK
    /// ended the cursor's transaction: the server keeps the cursor in the
    /// connection's table past the end (turborel#119), so the driver closes
    /// it first, and the statement runs.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Execute 'E']")]
    [Verifies("[DESIGN] D33")]
    public async Task AStatementRunsAgainAfterItsCursorsTransactionEnds()
    {
        server.Require();
        await using NativeConnection c = await Live.ConnectAsync();
        string t = await FiveRowsAsync(c);
        _ = await c.DoneAsync("COMMIT");
        PreparedStatement all = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N", TestContext.Current.CancellationToken);
        _ = await c.OpenScrollableAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken);
        _ = await c.DoneAsync("COMMIT");
        Assert.Equal(["1"], Texts(await c.OpenScrollableAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken)));
        _ = await c.DoneAsync("ROLLBACK");
        Assert.Equal(5, Assert.IsType<RowsOutcome>(await c.ExecuteAsync(all, [], TestContext.Current.CancellationToken)).Rows.Count);
        _ = await c.DoneAsync($"DROP TABLE {t} RESTRICT");
        _ = await c.DoneAsync("COMMIT");
    }

    // A table of five rows, N 1 to 5, in the connection's transaction.
    private static async Task<string> FiveRowsAsync(NativeConnection c)
    {
        string t = Live.Table("SCROLLED");
        _ = await c.DoneAsync($"CREATE TABLE {t} (N INTEGER)");
        _ = await c.DoneAsync($"INSERT INTO {t} VALUES (1), (2), (3), (4), (5)");
        return t;
    }

    private static Task<Batch> MoveAsync(NativeConnection c, PreparedStatement statement, Orientation move) =>
        c.FetchScrolledAsync(statement, move, 1, cancellationToken: TestContext.Current.CancellationToken);

    private static string?[] Texts(Batch batch) => [.. batch.Rows.Select(row => row[0]?.ToString())];
}
