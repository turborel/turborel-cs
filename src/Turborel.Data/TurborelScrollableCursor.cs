// A command's query read through a scrollable cursor (RULES.md D31)
// [CLIENT Prepared statements]: moved a row at a time by NEXT, PRIOR,
// FIRST, LAST, ABSOLUTE and RELATIVE, each move giving the row it reaches,
// or none past either end, the cursor left there. Granted `scroll`, the
// server's cursor moves [PROTOCOL Fetch 'F']; otherwise the rows are read
// whole and the cursor moves among them by the same rules.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Protocol;
using Turborel.Data.Session;

namespace Turborel.Data;

/// <summary>A query's rows through a cursor that moves either way, opened by <see cref="TurborelCommand.ExecuteScrollableAsync"/>.</summary>
public sealed class TurborelScrollableCursor : IAsyncDisposable, IDisposable
{
    private readonly NativeConnection _native;
    private readonly PreparedStatement _statement;
    private readonly IReadOnlyList<IReadOnlyList<object?>>? _held;

    // Of a server's cursor: its first row, sent as it opened, which leaves
    // the server's cursor on it while the program's is before the first row,
    // until the first move.
    private readonly IReadOnlyList<object?>? _first;
    private bool _opening;

    // Of rows held: the cursor's place, 0 before the first, Count + 1 after the last.
    private long _place;
    private bool _closed;

    private TurborelScrollableCursor(NativeConnection native, PreparedStatement statement, IReadOnlyList<object?>? first, IReadOnlyList<IReadOnlyList<object?>>? held)
    {
        (_native, _statement, _first, _held, _opening) = (native, statement, first, held, held is null);

        // Its statement released as it is disposed, or, reclaimed undisposed,
        // before the connection next prepares, executes or queries (RULES.md D37).
        native.Keep(statement, this, cursor: held is null);
    }

    /// <summary>Gets the query's columns.</summary>
    public IReadOnlyList<Column> Columns => _statement.Columns;

    /// <summary>Gets a value indicating whether the server's cursor moves, its <c>scroll</c> granted; otherwise the rows were read whole.</summary>
    public bool IsServerCursor => _held is null;

    /// <summary>Moves to the next row, waiting as <see cref="NextAsync"/> does.</summary>
    /// <returns>The row, or null past the last.</returns>
    public IReadOnlyList<object?>? Next() => NextAsync().GetAwaiter().GetResult();

    /// <summary>Moves to the row before, waiting as <see cref="PriorAsync"/> does.</summary>
    /// <returns>The row, or null before the first.</returns>
    public IReadOnlyList<object?>? Prior() => PriorAsync().GetAwaiter().GetResult();

    /// <summary>Moves to the first row, waiting as <see cref="FirstAsync"/> does.</summary>
    /// <returns>The row, or null if there are none.</returns>
    public IReadOnlyList<object?>? First() => FirstAsync().GetAwaiter().GetResult();

    /// <summary>Moves to the last row, waiting as <see cref="LastAsync"/> does.</summary>
    /// <returns>The row, or null if there are none.</returns>
    public IReadOnlyList<object?>? Last() => LastAsync().GetAwaiter().GetResult();

    /// <summary>Moves to the <paramref name="row"/>th row, waiting as <see cref="AbsoluteAsync"/> does.</summary>
    /// <param name="row">The row's place, from the last if negative.</param>
    /// <returns>The row, or null past either end.</returns>
    public IReadOnlyList<object?>? Absolute(long row) => AbsoluteAsync(row).GetAwaiter().GetResult();

    /// <summary>Moves <paramref name="rows"/> rows, waiting as <see cref="RelativeAsync"/> does.</summary>
    /// <param name="rows">How far, back if negative.</param>
    /// <returns>The row, or null past either end.</returns>
    public IReadOnlyList<object?>? Relative(long rows) => RelativeAsync(rows).GetAwaiter().GetResult();

    /// <summary>Moves the cursor by <paramref name="move"/>, waiting as <see cref="MoveAsync"/> does.</summary>
    /// <param name="move">How it moves.</param>
    /// <returns>The row it reaches, or null past either end.</returns>
    public IReadOnlyList<object?>? Move(Orientation move) => MoveAsync(move).GetAwaiter().GetResult();

    /// <summary>Closes the cursor, waiting as <see cref="DisposeAsync"/> does.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>Moves to the next row.</summary>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The row, or null past the last.</returns>
    /// <exception cref="TurborelException">The server's failure, the cursor where it was; a connection failure.</exception>
    public Task<IReadOnlyList<object?>?> NextAsync(CancellationToken cancellationToken = default) => MoveAsync(Orientation.Next, cancellationToken);

    /// <summary>Moves to the row before.</summary>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The row, or null before the first.</returns>
    /// <exception cref="TurborelException">The server's failure, the cursor where it was; a connection failure.</exception>
    public Task<IReadOnlyList<object?>?> PriorAsync(CancellationToken cancellationToken = default) => MoveAsync(Orientation.Prior, cancellationToken);

    /// <summary>Moves to the first row.</summary>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The row, or null if there are none.</returns>
    /// <exception cref="TurborelException">The server's failure, the cursor where it was; a connection failure.</exception>
    public Task<IReadOnlyList<object?>?> FirstAsync(CancellationToken cancellationToken = default) => MoveAsync(Orientation.First, cancellationToken);

    /// <summary>Moves to the last row.</summary>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The row, or null if there are none.</returns>
    /// <exception cref="TurborelException">The server's failure, the cursor where it was; a connection failure.</exception>
    public Task<IReadOnlyList<object?>?> LastAsync(CancellationToken cancellationToken = default) => MoveAsync(Orientation.Last, cancellationToken);

    /// <summary>Moves to the <paramref name="row"/>th row, counted from the last if negative; 0 is before the first.</summary>
    /// <param name="row">The row's place.</param>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The row, or null past either end.</returns>
    /// <exception cref="TurborelException">The server's failure, the cursor where it was; a connection failure.</exception>
    public Task<IReadOnlyList<object?>?> AbsoluteAsync(long row, CancellationToken cancellationToken = default) => MoveAsync(Orientation.Absolute(row), cancellationToken);

    /// <summary>Moves <paramref name="rows"/> rows on, or back if negative.</summary>
    /// <param name="rows">How far.</param>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The row, or null past either end.</returns>
    /// <exception cref="TurborelException">The server's failure, the cursor where it was; a connection failure.</exception>
    public Task<IReadOnlyList<object?>?> RelativeAsync(long rows, CancellationToken cancellationToken = default) => MoveAsync(Orientation.Relative(rows), cancellationToken);

    /// <summary>Moves the cursor by <paramref name="move"/>.</summary>
    /// <param name="move">How it moves.</param>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The row it reaches, or null past either end.</returns>
    /// <exception cref="TurborelException">The server's failure, the cursor where it was; a connection failure; SQLSTATE TB910 once it is closed.</exception>
    public async Task<IReadOnlyList<object?>?> MoveAsync(Orientation move, CancellationToken cancellationToken = default)
    {
        if (_closed)
        {
            throw Misuse.Of("[DESIGN] the scrollable cursor is closed");
        }

        if (_held is { } rows)
        {
            _place = Placed(_place, rows.Count, move);
            return _place >= 1 && _place <= rows.Count ? rows[(int)(_place - 1)] : null;
        }

        if (_opening && move.Kind == OrientationKind.Next)
        {
            _opening = false;
            return _first;
        }

        // Before its first move the program's cursor is before the first
        // row, the server's on it: a move counted from where it is starts
        // from before the first row.
        Orientation sent = (_opening, move.Kind) switch
        {
            (true, OrientationKind.Relative) => Orientation.Absolute(Math.Max(move.Offset, 0)),
            (true, OrientationKind.Prior) => Orientation.Absolute(0),
            _ => move,
        };
        Batch batch = await _native.FetchScrolledAsync(_statement, sent, 1, cancellationToken: cancellationToken).ConfigureAwait(false);

        // A move that failed left both cursors where they were.
        _opening = false;
        return batch.Rows.Count > 0 ? batch.Rows[0] : null;
    }

    /// <summary>Closes the cursor, and destroys its statement.</summary>
    /// <returns>The task.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        if (_native.IsLost)
        {
            return;
        }

        if (_held is null)
        {
            await _native.CloseCursorAsync(_statement).ConfigureAwait(false);
        }

        _native.Forget(_statement);
        await _native.DeallocateAsync(_statement).ConfigureAwait(false);
        _native.Released(_statement);
    }

    /// <summary>
    /// The place a cursor over <paramref name="count"/> rows reaches from
    /// <paramref name="place"/> by <paramref name="move"/>, as SQL's FETCH
    /// moves a scrollable cursor (ISO/IEC 9075:1992 §13.3 GR3): 0 before the
    /// first row, <paramref name="count"/> + 1 after the last.
    /// </summary>
    /// <param name="place">Where it is.</param>
    /// <param name="count">How many rows there are.</param>
    /// <param name="move">How it moves.</param>
    /// <returns>Where it is then.</returns>
    internal static long Placed(long place, long count, Orientation move)
    {
        long after = count + 1;
        long target = move.Kind switch
        {
            OrientationKind.Next => place + 1,
            OrientationKind.Prior => place - 1,
            OrientationKind.First => 1,
            OrientationKind.Last => count,
            OrientationKind.Absolute => move.Offset >= 0 ? move.Offset : count + 1 + move.Offset,
            _ => place + move.Offset,
        };
        if (move.Kind == OrientationKind.Relative && move.Offset == 0)
        {
            return place;
        }

        // A move that reaches no row leaves the cursor before the first, or
        // after the last, as its direction says.
        bool forward = move.Kind switch
        {
            OrientationKind.Next or OrientationKind.Last => true,
            OrientationKind.Prior or OrientationKind.First => false,
            OrientationKind.Absolute => move.Offset > 0,
            _ => move.Offset > 0,
        };
        return target >= 1 && target <= count ? target : forward ? after : 0;
    }

    /// <summary>Opens the cursor of <paramref name="statement"/>, a query, with <paramref name="values"/>.</summary>
    /// <param name="native">The connection.</param>
    /// <param name="statement">The statement, which the cursor destroys as it closes.</param>
    /// <param name="values">One value for each parameter.</param>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The cursor, before its first row.</returns>
    internal static async Task<TurborelScrollableCursor> OpenAsync(NativeConnection native, PreparedStatement statement, IReadOnlyList<object?> values, CancellationToken cancellationToken)
    {
        if (native.Has(Capabilities.Scroll))
        {
            // An Execute sends at least one row; the program's cursor stays
            // before it until it moves.
            Batch first = await native.OpenScrollableAsync(statement, values, 1, cancellationToken: cancellationToken).ConfigureAwait(false);
            return new TurborelScrollableCursor(native, statement, first.Rows.Count > 0 ? first.Rows[0] : null, null);
        }

        Outcome outcome = await native.ExecuteAsync(statement, values, cancellationToken).ConfigureAwait(false);
        return new TurborelScrollableCursor(native, statement, null, outcome is RowsOutcome all ? all.Rows : []);
    }
}
