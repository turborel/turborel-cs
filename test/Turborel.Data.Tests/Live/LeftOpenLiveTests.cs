// Cursors a transaction's end left open, against a real turboreld
// (RULES.md R-TEST-8, D33, turborel#119) [PROTOCOL Execute 'E']: a forward
// cursor with rows left across COMMIT or ROLLBACK, its statement opened or
// executed again; one fetched after the end, which the server lets go; and
// an ADO.NET reader left unread across Commit or Rollback, the command run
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
    /// A forward cursor with rows left, its transaction ended by COMMIT or
    /// ROLLBACK, is opened and executed again; one fetched after the end,
    /// refused 24000 as closed, is opened again too, its Close's 24000
    /// passed over.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Execute 'E']")]
    [Verifies("[DESIGN] D33")]
    public async Task AForwardCursorsStatementRunsAgain()
    {
        server.Require();
        await using NativeConnection c = await Live.ConnectAsync();
        string t = Live.Table("LEFT");
        _ = await c.DoneAsync($"CREATE TABLE {t} (N INTEGER)");
        _ = await c.DoneAsync($"INSERT INTO {t} VALUES (1), (2), (3)");
        _ = await c.DoneAsync("COMMIT");
        PreparedStatement all = await c.PrepareAsync($"SELECT N FROM {t} ORDER BY N", TestContext.Current.CancellationToken);

        foreach (string end in new[] { "COMMIT", "ROLLBACK" })
        {
            Assert.True((await c.OpenCursorAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken)).More);
            _ = await c.DoneAsync(end);
            Assert.Equal(3, Assert.IsType<RowsOutcome>(await c.ExecuteAsync(all, [], TestContext.Current.CancellationToken)).Rows.Count);
            Assert.True((await c.OpenCursorAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken)).More);
            _ = await c.DoneAsync(end);
            Assert.True((await c.OpenCursorAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken)).More);
            await c.CloseCursorAsync(all, cancellationToken: TestContext.Current.CancellationToken);
        }

        _ = await c.OpenCursorAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken);
        _ = await c.DoneAsync("COMMIT");
        Assert.Equal("24000", (await Assert.ThrowsAsync<TurborelException>(() => c.FetchAsync(all, 1, cancellationToken: TestContext.Current.CancellationToken))).SqlState);
        Assert.True((await c.OpenCursorAsync(all, [], 1, cancellationToken: TestContext.Current.CancellationToken)).More);
        await c.CloseCursorAsync(all, cancellationToken: TestContext.Current.CancellationToken);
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
