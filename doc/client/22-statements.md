# Statements and Cursors

[Contents](README.md)

## NAME

`NativeConnection`'s statements: direct statements and their outcomes,
rows streamed to a sink, several statements in one request, prepared
statements, cursors and numbered cursors, and what a completion tells.

## SYNOPSIS

```csharp
namespace Turborel.Data.Session;

public sealed partial class NativeConnection
{
    public bool Autocommit { get; set; }
    public string? Warning { get; }

    public Task<Outcome> QueryAsync(string sql, CancellationToken cancellationToken = default);
    public Task<Streamed> QueryIntoAsync(string sql, IRowSink sink, CancellationToken cancellationToken = default);
    public Task<Ran> QueryManyAsync(string sql, CancellationToken cancellationToken = default);

    public Task<PreparedStatement> PrepareAsync(string sql, CancellationToken cancellationToken = default);
    public Task<Outcome> ExecuteAsync(PreparedStatement statement, IReadOnlyList<object?> values,
        CancellationToken cancellationToken = default);
    public Task<Batch> OpenCursorAsync(PreparedStatement statement, IReadOnlyList<object?> values, uint rows,
        uint cursor = 0, CancellationToken cancellationToken = default);
    public Task<Batch> FetchAsync(PreparedStatement statement, uint rows, uint cursor = 0,
        CancellationToken cancellationToken = default);
    public Task<Batch> OpenScrollableAsync(PreparedStatement statement, IReadOnlyList<object?> values, uint rows,
        uint cursor = 0, CancellationToken cancellationToken = default);
    public Task<Batch> FetchScrolledAsync(PreparedStatement statement, Orientation move, uint rows, uint cursor = 0,
        CancellationToken cancellationToken = default);
    public Task CloseCursorAsync(PreparedStatement statement, uint cursor = 0, CancellationToken cancellationToken = default);
    public Task<PreparedStatement> DescribeAsync(PreparedStatement statement, CancellationToken cancellationToken = default);
    public Task<IReadOnlyList<Column>> DescribeCursorAsync(PreparedStatement statement, uint cursor = 0,
        CancellationToken cancellationToken = default);
    public Task DeallocateAsync(PreparedStatement statement, CancellationToken cancellationToken = default);

    public ulong? RowsAffected { get; }
    public IReadOnlyList<string> LastGenerated { get; }
    public Timing? ServerTime { get; }
    public ulong? CommitPosition { get; }
    public IReadOnlyList<TurborelException> Conditions { get; }
    public IReadOnlyList<TurborelException> TakeConditions();
}

public abstract record Outcome;
public sealed record RowsOutcome(IReadOnlyList<Column> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows) : Outcome;
public sealed record DoneOutcome(Completed Completion) : Outcome;
public sealed record Streamed(ulong? RowsSent, Completed? Completion);
public sealed record Batch(IReadOnlyList<IReadOnlyList<object?>> Rows, bool More)
{
    public Completed? Completion { get; init; }
}

public enum OrientationKind { Next, Prior, First, Last, Absolute, Relative }
public readonly record struct Orientation(OrientationKind Kind, long Offset)
{
    public static Orientation Next { get; }
    public static Orientation Prior { get; }
    public static Orientation First { get; }
    public static Orientation Last { get; }
    public static Orientation Absolute(long row);
    public static Orientation Relative(long rows);
}
public sealed record Ran(IReadOnlyList<Outcome> Outcomes, TurborelException? Failure);
public interface IRowSink
{
    void Columns(IReadOnlyList<Column> columns);
    void Rows(IReadOnlyList<IReadOnlyList<object?>> rows);
}
public sealed class PreparedStatement
{
    public IReadOnlyList<Parameter> Inputs { get; }
    public IReadOnlyList<DynamicParameter> Parameters { get; }
    public SqlName? Procedure { get; }
    public IReadOnlyList<Column> Columns { get; }
}
public sealed class Completed
{
    public int SqlCode { get; }
    public string SqlState { get; }
    public bool IsWarning { get; }
    public bool InTransaction { get; }
    public ulong? Position { get; }
    public ulong? RowCount { get; }
    public IReadOnlyList<string> Generated { get; }
    public IReadOnlyList<TurborelException> Conditions { get; }
    public Timing? Time { get; }
}

namespace Turborel.Data.Protocol;

public sealed record Column(string? Name, DataType Type, bool NotNull)
{
    public DeclaredType? Declared { get; init; }
    public string TypeWritten { get; }
}
public sealed record DeclaredType(string Name, string Written);
public sealed record Parameter(bool Varying, DataType Type);
public sealed record DynamicParameter(ParameterMode Mode, uint? Ordinal, Parameter Parameter)
{
    public bool TakesValue { get; }
    public bool GivesValue { get; }
}
public enum ParameterMode { In = 1, InOut = 2, Out = 4 }
public readonly record struct Timing(ulong Total, ulong Queued, ulong Locks);
```

## DESCRIPTION

### Direct statements

`QueryAsync` runs one direct SQL statement by Query. A query is answered
by its Description, its rows in batches and its Complete, given whole as
a `RowsOutcome`; another statement by its Complete, a `DoneOutcome`,
SQLCODE 0, or 100 with SQLSTATE 02000 for a change of no row. Each
Notice and Status before the completion is taken on the way
([Connections](21-connections.md)). `QueryIntoAsync` gives a query's
columns, then each batch of rows as it comes, to `sink`, and returns how
many rows it sent, or another statement's completion. `QueryManyAsync`,
once `multi-statement` is granted, runs several statements in one
request, each in order, and gives each outcome and the failure of the
one that stopped the rest; text of no statement completes once.

A statement that fails before its first batch is sent is answered by its
Error alone, with no Description or Rows; its notices and Status still
come first. Once a batch has gone, the rows stream and an Error may
follow them.

A reply whose frame is whole but holds a value the client cannot take
fails its statement with that value's error, SQLCODE -916, or -900 of
JSON past Turborel's limits; the rest of the statement's replies are read
past first, so the next statement gets its own, and the connection goes
on. Of several statements in one request, the rest of the request's
replies are read past. A query's rows end at a Suspended as at its
Complete, as turborel-client's query reads them.

With `Autocommit`, each statement is its own transaction, committed as
it succeeds and rolled back as it fails, within the request.
`InTransaction` says whether a transaction is active after each.
`Warning` is the SQLSTATE of the warning the last statement completed
with, of a query once all its rows were read.

### Prepared statements

`PrepareAsync` prepares a statement whose dynamic parameters are written
`?`, numbering it for the connection. `Inputs` are the types of the
parameters an execution gives values for, in the order of their `?`
marks: a parameter is `Varying` where the server gives it CHARACTER
VARYING of the longest length, as it does of one whose type the
statement does not decide. `Columns` are a query's, or a CALL's output
parameters', one for each `?` of an OUT or INOUT parameter; an INOUT `?`
is both an input and a column. The statement is valid across
transactions until it is deallocated or the session reset.

`Parameters` gives every `?`, each a `DynamicParameter` of its `Mode`,
its `Ordinal` position and its `Parameter` type, as turborel-client's
`parameters` gives them. Once the server grants `parameter-modes`, which
connecting asks for, a `?` of a CALL of an SQL-invoked procedure has the
mode and the ordinal position, from 1, of the procedure's parameter
whose argument holds it: `In`, `InOut` or `Out`, OUT ones listed too,
and several `?` marks of one IN argument each that parameter's.
`TakesValue` says an execution gives it a value, of IN and INOUT;
`GivesValue` says the CALL's row gives its value, of INOUT and OUT.
`Procedure` is the procedure's specific name, its schema and name. Of
another statement, or of a server that tells no modes, `Parameters` are
the inputs, each `In` of no position, and `Procedure` is null. A mode of
no code, or a position of 0, fails the connection.

A column's `Type` is the tag its values are written by, so an INTEGER
column and a NUMERIC(10,0) one are both an exact numeric type of
precision 10 and scale 0. Once the server grants `declared-types`, which
connecting asks for, a Prepared's and a Description's columns carry their
`Declared` type: its `Name`, as the Information Schema's DATA_TYPE gives
it, as INTEGER, DECIMAL or USER-DEFINED, and its type as SQL `Written`, as
DECIMAL(9,2) or INTEGER ARRAY[3]. `TypeWritten` is the declared type
where the server told it, else the type as its tag writes it, as
NUMERIC(10,0) or FLOAT(53). The values are read by their tags as ever.
Declared types not one for each column fail the connection.

`ExecuteAsync` runs it with one value for each input, of the types
[Values](23-values.md) lists: a query's rows, all of them; a CALL's one
row of its output parameters; another statement's completion.
`OpenCursorAsync` opens a query's cursor and gives at most `rows` rows,
all if 0, and whether it has more; `FetchAsync` gives the next;
`CloseCursorAsync` closes it, and the last row's batch closes it too.
Under `Autocommit`, with `fetch-ends` granted, the cursor's transaction
ends as the cursor does: committed by the fetch of its last row or its
close, rolled back by a failing fetch; without it, a cursor left open
keeps its transaction. With `cursors` granted, `cursor` numbers one of
several cursors of the statement open at once; without it, only 0 is
taken. With `describe` granted, `DescribeAsync` describes the statement
again, and `DescribeCursorAsync` an open cursor's columns.
`DeallocateAsync` destroys the statement. A batch that ends the rows
carries its `Completion`, of no data, SQLSTATE 02000, if no row was
sent.

With `scroll` granted, which connecting asks for, `OpenScrollableAsync`
opens a query's cursor scrollable and gives its first rows as
`OpenCursorAsync` does *(extension)*. It is read-only, and stays open
past its last row until `CloseCursorAsync` or its transaction's end;
under `Autocommit` with `fetch-ends`, its transaction ends at its close
alone. `FetchScrolledAsync` moves it first by an `Orientation`, `Next`,
`Prior`, `First`, `Last`, `Absolute(j)`, the jth row, from the last if j
is negative, or `Relative(j)`, j rows on or back, then gives at most
`rows` rows, the row moved to first and each after it the next. A move
before the first row or after the last gives none, `More` false, the
cursor left there and open. A fetch that fails leaves the cursor where
it was. A move other than `Next` on a cursor opened forward is refused
by the server, SQLSTATE 42000, the cursor left open. Without `scroll`,
`OpenScrollableAsync`, and a move other than `Next`, are refused before
anything is sent (RULES.md D31).

The server keeps a cursor open past its transaction's end, a scrollable
one or a forward one with rows left (turborel#119), so before a
statement runs again on that cursor, by any method, the connection
closes one its transaction's COMMIT or ROLLBACK left open, a Close
refused as not open passed over (RULES.md D33).

### What a completion tells

`Completed` is a statement's completion. What its tail tells depends on
what was granted: `RowCount` and `Time` with `row-counts`, the rows a
statement changed or a query returned and the server's time in
microseconds, total, queued for a worker before it, and waiting for locks
within it; `Generated` with `generated-values`, each identity value an
INSERT generated, as SQL writes it, in the order of its rows;
`Position` with `commit-position`, the log position of the commit it
made; and `Conditions` with `conditions`, each condition it raised.
The connection keeps the last statement's: `RowsAffected`,
`LastGenerated`, `ServerTime`, `Conditions`, and `CommitPosition`, the
last commit's of any statement. `TakeConditions` takes the conditions,
so each is told once.

## ERRORS

| SQLSTATE | SQLCODE | When |
|---|---|---|
| (the statement's) | | The server's failure of the statement, whole ([Errors](30-errors.md)) |
| 07001 | -921 | The values are not one for each parameter |
| 07006 | -921 | A string value longer than the longest of its kind, 32767 characters or octets, refused by the server, never cut |
| 24000 | -501 | A cursor opened while open, fetched or closed while not open, or its statement deallocated while it is open |
| 42000 | -103 | A move other than `Next` on a cursor opened forward, the cursor left open |
| 26000 | -921 | A statement that is no more, as after Reset or Deallocate |
| 22000 | -301 | A value to send is of no type the protocol carries |
| 08006 | -919 | A method of a capability not granted, before anything is sent, the connection kept; a reply out of place, or the connection lost |
| TB916 | -916 | A reply holding a value the client cannot take: the statement fails, the rest of its replies read past, and the connection goes on |
| TB910 | -910 | A null where a value is needed |

## EXAMPLES

See [Running Queries](../user/03-queries.md) and
[Prepared Statements](../user/04-prepared-statements.md).

## STANDARD

[PROTOCOL Query 'Q'], [PROTOCOL Prepare 'P'], [PROTOCOL Execute 'E'],
[PROTOCOL Fetch 'F'], [PROTOCOL Close 'C'], [PROTOCOL Deallocate 'D'],
[PROTOCOL Describe 'Y'], [PROTOCOL Prepared 'P'], [PROTOCOL Parameter modes], [PROTOCOL Complete 'K']
and [PROTOCOL Conversations] of
[The Native Protocol](https://github.com/turborel/turborel/blob/main/doc/client/05-protocol.md);
[CLIENT Running statements], [CLIENT Prepared statements],
[CLIENT Controlling the session] and [CLIENT What the server tells] of
[The Client Library](https://github.com/turborel/turborel/blob/main/doc/client/03-library.md).

## SEE ALSO

[Connections](21-connections.md), [Values](23-values.md),
[Errors](30-errors.md).
