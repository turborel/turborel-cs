// Cursors a transaction's end closes, against a real turboreld (RULES.md
// R-TEST-8, D33) [PROTOCOL Execute 'E']: a forward or a scrollable cursor
// open across COMMIT and ROLLBACK, its statement executed again with no
// Close sent, and a Fetch of it after the end refused, 24000; and an
// ADO.NET reader left unread across Commit or Rollback, the command run
// again once it is closed.

using System.Threading.Tasks;
using Turborel.Data.Session;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Live;

/// <summary>Live tests of cursors left open by their transaction's end.</summary>
/// <param name="server">The live server.</param>
public sealed class LeftOpenLiveTests(LiveServer server)
{
    /// <summary>
    /// A transaction's end closes every cursor opened in it: a forward
    /// cursor with rows left and a scrollable one, open across COMMIT and
    /// then ROLLBACK, are opened again by an Execute of their statement with
    /// no Close sent; a Fetch of one after the end is refused, 24000, saying
    /// it was closed as its transaction ended.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Execute 'E']")]
    [Verifies("[PROTOCOL Fetch 'F']")]
    [Verifies("[DESIGN] D33")]
    public async Task ATransactionsEndClosesItsCursors()
    {
        server.Require();
        await using NativeConnection c = await Live.ConnectAsync();
        string t = Live.Table("LEFT");
        _ = await c.DoneAsync($"CREATE TABLE {t} (N INTEGER)");
        _ = await c.DoneAsync($"INSERT INTO {t} VALUES (1), (2), (3)");
        _ = await c.DoneAsync("COMMIT");
        PreparedStatement forward = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N", TestContext.Current.CancellationToken);
        PreparedStatement scrolled = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N DESC", TestContext.Current.CancellationToken);

        foreach (string end in new[] { "COMMIT", "ROLLBACK" })
        {
            Assert.True((await c.OpenCursorAsync(forward, [], 1, cancellationToken: TestContext.Current.CancellationToken)).More);
            Assert.True((await c.OpenScrollableAsync(scrolled, [], 1, cancellationToken: TestContext.Current.CancellationToken)).More);
            _ = await c.DoneAsync(end);
            Assert.Single((await c.OpenCursorAsync(forward, [], 1, cancellationToken: TestContext.Current.CancellationToken)).Rows);
            Assert.Equal(3, Assert.IsType<RowsOutcome>(await c.ExecuteAsync(scrolled, [], TestContext.Current.CancellationToken)).Rows.Count);
            _ = await c.DoneAsync(end);
        }

        _ = await c.OpenCursorAsync(forward, [], 1, cancellationToken: TestContext.Current.CancellationToken);
        _ = await c.DoneAsync("COMMIT");
        TurborelException closed = await Assert.ThrowsAsync<TurborelException>(() => c.FetchAsync(forward, 1, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(("24000", false), (closed.SqlState, c.IsLost));
        _ = await c.DoneAsync($"DROP TABLE {t} RESTRICT");
        _ = await c.DoneAsync("COMMIT");
    }

    /// <summary>
    /// An ADO.NET reader left unread keeps its transaction from being
    /// committed or rolled back, TB910, until it is closed; then the
    /// transaction ends and the command runs again.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[DESIGN] D33")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The statement's text is the test's own, of a table name the test makes.")]
    public async Task AReaderLeftUnreadRunsAgainOnceClosed()
    {
        server.Require();
        await using var connection = new TurborelConnection($"host=127.0.0.1:{LiveServer.Port};user=ann;tls_mode=disable;passfile=/nonexistent;pooling=false");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        string t = Live.Table("LEFT");
        await using (TurborelCommand make = connection.CreateCommand())
        {
            make.CommandText = $"CREATE TABLE {t} (N INTEGER)";
            _ = await make.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            make.CommandText = $"INSERT INTO {t} VALUES (1), (2), (3)";
            _ = await make.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using TurborelCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT N FROM {t} WHERE N > ? ORDER BY N";
        _ = command.Parameters.AddWithValue("low", 0);
        await command.PrepareAsync(TestContext.Current.CancellationToken);
        foreach (bool commit in new[] { true, false })
        {
            await using var transaction = (TurborelTransaction)await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            command.Transaction = transaction;
            TurborelDataReader reader = await command.ExecuteReaderAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
            TurborelException open = await Assert.ThrowsAsync<TurborelException>(() => commit ? transaction.CommitAsync(TestContext.Current.CancellationToken) : transaction.RollbackAsync(TestContext.Current.CancellationToken));
            Assert.Equal("TB910", open.SqlState);
            await reader.DisposeAsync();
            await (commit ? transaction.CommitAsync(TestContext.Current.CancellationToken) : transaction.RollbackAsync(TestContext.Current.CancellationToken));
            command.Transaction = null;
            Assert.Equal(1, await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is { } first ? int.Parse(first.ToString()!, System.Globalization.CultureInfo.InvariantCulture) : 0);
        }

        command.CommandText = $"DROP TABLE {t} RESTRICT";
        command.Parameters.Clear();
        _ = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
