# TurborelCommand

[Contents](README.md)

## NAME

`TurborelCommand`: a statement to run on a connection, its dynamic
parameters written `?`, run directly or prepared, read by a reader or
as a scalar.

## SYNOPSIS

```csharp
namespace Turborel.Data;

public sealed class TurborelCommand : DbCommand
{
    public TurborelCommand();
    public TurborelCommand(string commandText, TurborelConnection? connection = null);

    public override string CommandText { get; set; }
    public override int CommandTimeout { get; set; }        // 30
    public override CommandType CommandType { get; set; }   // Text
    public new TurborelConnection? Connection { get; set; }
    public new TurborelTransaction? Transaction { get; set; }
    public new TurborelParameterCollection Parameters { get; }

    public override Task PrepareAsync(CancellationToken cancellationToken = default);
    public Task DeriveParametersAsync(CancellationToken cancellationToken = default);
    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken);
    public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken);
    public new Task<TurborelDataReader> ExecuteReaderAsync(CommandBehavior behavior = CommandBehavior.Default,
        CancellationToken cancellationToken = default);
    public Task<TurborelScrollableCursor> ExecuteScrollableAsync(CancellationToken cancellationToken = default);
    public TurborelScrollableCursor ExecuteScrollable();
    public override void Cancel();

    // Prepare, DeriveParameters, ExecuteNonQuery, ExecuteScalar, ExecuteReader and ExecuteScrollable wait on the same tasks.
}

public sealed class TurborelScrollableCursor : IAsyncDisposable, IDisposable
{
    public IReadOnlyList<Column> Columns { get; }
    public bool IsServerCursor { get; }
    public Task<IReadOnlyList<object?>?> NextAsync(CancellationToken cancellationToken = default);
    public Task<IReadOnlyList<object?>?> PriorAsync(CancellationToken cancellationToken = default);
    public Task<IReadOnlyList<object?>?> FirstAsync(CancellationToken cancellationToken = default);
    public Task<IReadOnlyList<object?>?> LastAsync(CancellationToken cancellationToken = default);
    public Task<IReadOnlyList<object?>?> AbsoluteAsync(long row, CancellationToken cancellationToken = default);
    public Task<IReadOnlyList<object?>?> RelativeAsync(long rows, CancellationToken cancellationToken = default);
    public Task<IReadOnlyList<object?>?> MoveAsync(Orientation move, CancellationToken cancellationToken = default);
    public ValueTask DisposeAsync();

    // Next, Prior, First, Last, Absolute, Relative, Move and Dispose wait on the same tasks.
}
```

## DESCRIPTION

`CommandText` is a statement whose dynamic parameters are written `?`,
given by `Parameters` in the order of their marks; a parameter's name is
the program's own ([TurborelParameter](05-api-parameter.md)). A command
of no parameters, not prepared, runs as one Query: its text one statement
or, where the server grants `multi-statement`, several, split as the
server splits them, each statement's result read in turn by the reader's
`NextResult`. A command of parameters is prepared, executed and
deallocated. `PrepareAsync` prepares it once, so each run after executes
it with no Prepare; it stays prepared until its text or connection
changes, and is prepared again on a session renewed, as a pooled
connection is given back and taken again. A server holds at most
SERVER.MAX_STATEMENTS statements on a connection, 1024 by default, so a
statement the command lets go of is released (RULES.md D37).
`DisposeAsync` deallocates it at once, unless a reader is open on the
connection; `Dispose`, a new text or a new connection let go of it, and
it is deallocated before the connection next prepares, executes or
queries. A command
the garbage collector reclaims undisposed lets go of it too, deallocated
before the connection next prepares, executes or queries. A pool's reset deallocates every
statement of a connection given back, and a scrollable cursor releases
its own as it is disposed or reclaimed. A
command made by a data source's `CreateCommand` runs on a connection of
its own, opened from the source and closed with its reader. A query executed opens a cursor, its first rows read before the reader is
given and the rest fetched 1000 at a time as the reader reads them
(RULES.md D20). A statement that fails before its first batch is sent is
answered by its Error alone, so `ExecuteReaderAsync` throws its failure,
a Query's and a cursor's alike, and gives no reader of columns; one that
fails after a batch has gone fails as the reader reads.

`ExecuteReaderAsync` gives a reader of the statement's rows as they come
([TurborelDataReader](04-api-data-reader.md));
`CommandBehavior.CloseConnection` closes the connection with it. A
reader reads forward only, as ADO.NET's readers do.

`ExecuteScrollableAsync` gives the rows of the command's query through a
cursor that moves either way *(extension)*, on the command's own
connection. It starts before the first row. `NextAsync`, `PriorAsync`,
`FirstAsync`, `LastAsync`, `AbsoluteAsync` (the nth row, from the last
if n is negative) and `RelativeAsync` (n rows on, or back) each move it
and give the row it reaches, or null past either end, the cursor left
there. With `scroll` granted the server's cursor moves, a row a request
([Statements](22-statements.md)); otherwise the rows are read whole and
the cursor moves among them by the same rules, and `IsServerCursor` is
false. A move that fails leaves the cursor where it was. Disposing it
closes the cursor and destroys its statement (RULES.md D31).
`ExecuteNonQueryAsync` runs the statement, reading what it gives, and
returns the rows it changed, summed over a Query's statements, or -1 of
a query or a statement that counts none. `ExecuteScalarAsync` returns
the first column of the first row, as `GetValue` gives it, or null of no
row.

A CALL's parameters are one for each `?`, OUT ones too, each its
`Direction` the mode of the procedure's parameter it stands in, as the
server tells it to a connection granted `parameter-modes`: `Input` of
IN, `InputOutput` of INOUT, `Output` of OUT. The IN and INOUT values are
sent, and the CALL's row sets each OUT and INOUT parameter's `Value` as
the reader reads its column, a null as `DBNull`, before the command
returns; a reader still reads the row. A direction not its `?`'s mode
is refused. Of another statement, or where no modes are told, every
parameter is an input. `DeriveParametersAsync` makes `Parameters` one
for each `?` of the statement, its direction set so and its value
null; the statement is prepared to be described and deallocated after,
unless the command keeps it prepared (RULES.md D22).

`CommandTimeout` is the seconds a statement may run, 0 for no limit:
once it runs out before the statement's first reply has come, a
cursor's first rows among them, the
statement is cancelled on the server, as `Cancel` cancels it, and fails,
SQLSTATE TB920, the session kept. `Cancel` sends the cancel at once,
over a connection of its own, while the command's statement runs, until
its reader closes, and nothing after, as a batch's `Cancel` does while
the batch runs. A Cancel names the session alone, and the server cancels
whatever statement runs as it arrives, so the connection writes no
request while one is in flight: once its connection has closed, the
server has acted on it, and a statement begun after is never cancelled
by it (RULES.md D38). The connection stays usable after a cancel. `CommandType` is `Text` alone.
`Transaction`, if set, is the connection's transaction.

## ERRORS

| SQLSTATE | SQLCODE | When |
|---|---|---|
| (the statement's) | | The server's failure of the statement ([Errors](30-errors.md)) |
| TB920 | -920 | The statement cancelled, by `Cancel` or its timeout |
| 22000 | -301 | A parameter's value of a type the protocol does not carry |
| TB910 | -910 | No connection, or a closed one; `Prepare` of a command of a data source, which has none; a reader open on the connection; a transaction not the connection's; a `CommandType` other than `Text`; a parameter's direction not its `?`'s mode, or not `Input` where no modes are told |

## EXAMPLES

See [Running Queries](../user/03-queries.md) and
[Prepared Statements](../user/04-prepared-statements.md) of the User's
Guide.

## STANDARD

ADO.NET's `DbCommand`, of `System.Data.Common`; RULES.md D2, D17, D18,
D20 and D22. [CLIENT Running statements] and [CLIENT Prepared statements] of
[The Client Library](https://github.com/turborel/turborel/blob/main/doc/client/03-library.md);
[PROTOCOL Query 'Q'], [PROTOCOL Execute 'E'], [PROTOCOL Fetch 'F'] and
[PROTOCOL Parameter modes] of
[The Native Protocol](https://github.com/turborel/turborel/blob/main/doc/client/05-protocol.md).

## SEE ALSO

[TurborelDataReader](04-api-data-reader.md),
[TurborelParameter](05-api-parameter.md),
[Statements and Cursors](22-statements.md).
