// The standard API's command (RULES.md D2, D18): a statement whose dynamic
// parameters are written `?`, given by place. One of no parameters runs
// as a direct statement, its rows read as they come; one of parameters,
// or prepared, is prepared and executed, a query's rows read through its
// cursor a batch at a time [CLIENT Running statements] [CLIENT Prepared
// statements]. CommandTimeout cancels the statement on the server once it
// runs out, as a Canceller cancels it [CLIENT Running statements].

using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Session;

namespace Turborel.Data;

/// <summary>A statement to run on a connection.</summary>
public sealed class TurborelCommand : DbCommand
{
    /// <summary>The rows a cursor's fetch asks for at once.</summary>
    internal const uint FetchRows = 1000;

    private const int DefaultTimeout = 30;

    private (PreparedStatement Statement, NativeConnection On, ulong Renewals)? _kept;
    private bool _prepares;
    private string _text = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="TurborelCommand"/> class.</summary>
    public TurborelCommand()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="TurborelCommand"/> class of a statement and a connection.</summary>
    /// <param name="commandText">The statement, its parameters written <c>?</c>.</param>
    /// <param name="connection">The connection.</param>
    public TurborelCommand(string commandText, TurborelConnection? connection = null)
    {
        (CommandText, Connection) = (commandText, connection);
    }

    /// <inheritdoc/>
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string CommandText
    {
        get => _text;
        set
        {
            _text = value ?? string.Empty;
            Unprepare();
        }
    }

    /// <summary>Gets or sets the seconds the statement may run before it is cancelled; 0 for no limit; 30 by default.</summary>
    public override int CommandTimeout { get; set; } = DefaultTimeout;

    /// <summary>Gets or sets how the text is read: a statement alone, <see cref="CommandType.Text"/>.</summary>
    public override CommandType CommandType { get; set; } = CommandType.Text;

    /// <inheritdoc/>
    public override bool DesignTimeVisible { get; set; }

    /// <inheritdoc/>
    public override UpdateRowSource UpdatedRowSource { get; set; }

    /// <summary>Gets or sets the connection it runs on.</summary>
    public new TurborelConnection? Connection
    {
        get;
        set
        {
            field = value;
            Unprepare();
        }
    }

    /// <summary>Gets its parameters, in the order of the statement's <c>?</c> marks.</summary>
    public new TurborelParameterCollection Parameters { get; } = [];

    /// <summary>Gets or sets the transaction it runs in: the connection's, or none.</summary>
    public new TurborelTransaction? Transaction { get; set; }

    /// <inheritdoc/>
    protected override DbConnection? DbConnection
    {
        get => Connection;
        set => Connection = value as TurborelConnection ?? (value is null ? null : throw Misuse.Of("[DESIGN] a command of turborel's runs on a TurborelConnection"));
    }

    /// <inheritdoc/>
    protected override DbParameterCollection DbParameterCollection => Parameters;

    /// <inheritdoc/>
    protected override DbTransaction? DbTransaction
    {
        get => Transaction;
        set => Transaction = value as TurborelTransaction ?? (value is null ? null : throw Misuse.Of("[DESIGN] a command of turborel's runs in a TurborelTransaction"));
    }

    /// <inheritdoc/>
    public override void Prepare() => PrepareAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// Prepares the statement, so each run after executes it with no Prepare,
    /// until its text or connection changes; prepared again if its session
    /// was renewed, as a pooled connection is given back and taken again.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task.</returns>
    public override async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        NativeConnection native = Ready(Connection ?? throw Misuse.Of("[DESIGN] the command has no connection: a command of a data source is prepared on none"));
        await native.DropLetGoAsync(cancellationToken).ConfigureAwait(false);
        _prepares = true;
        _ = await KeptAsync(native, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes <see cref="Parameters"/> one parameter for each <c>?</c> of the
    /// statement, its direction the mode of the parameter it stands in: of a
    /// CALL, as the server tells them, which a connection asks for; else
    /// each an input. The statement is prepared to be described, and
    /// deallocated after unless it is kept prepared.
    /// </summary>
    public void DeriveParameters() => DeriveParametersAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc cref="DeriveParameters"/>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task.</returns>
    /// <exception cref="TurborelException">The statement's failure to prepare; SQLSTATE TB910 for a command not ready to run.</exception>
    public async Task DeriveParametersAsync(CancellationToken cancellationToken = default)
    {
        NativeConnection native = Ready(Connection ?? throw Misuse.Of("[DESIGN] the command has no connection"));
        await native.DropLetGoAsync(cancellationToken).ConfigureAwait(false);
        PreparedStatement? kept = await KeptAsync(native, cancellationToken).ConfigureAwait(false);
        PreparedStatement statement = kept ?? await native.PrepareAsync(CommandText, cancellationToken).ConfigureAwait(false);
        Parameters.Derive(statement);
        if (kept is null)
        {
            await native.DeallocateAsync(statement, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public override int ExecuteNonQuery() => ExecuteNonQueryAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        TurborelDataReader reader = await ExecuteReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            await reader.CloseAsync().ConfigureAwait(false);
            return reader.RecordsAffected;
        }
    }

    /// <inheritdoc/>
    public override object? ExecuteScalar() => ExecuteScalarAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        TurborelDataReader reader = await ExecuteReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && reader.FieldCount > 0 ? reader.GetValue(0) : null;
        }
    }

    /// <summary>Runs the statement and reads its rows as they come.</summary>
    /// <param name="behavior">How the reader behaves: <see cref="CommandBehavior.CloseConnection"/> closes the connection with it.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The reader.</returns>
    /// <exception cref="TurborelException">The statement's failure; SQLSTATE TB910 for a command not ready to run.</exception>
    public new async Task<TurborelDataReader> ExecuteReaderAsync(CommandBehavior behavior = CommandBehavior.Default, CancellationToken cancellationToken = default)
    {
        if (Connection is not null || Source is not { } source)
        {
            return await ExecuteOnAsync(Connection ?? throw Misuse.Of("[DESIGN] the command has no connection"), behavior, cancellationToken).ConfigureAwait(false);
        }

        // A command of a data source runs on a connection of its own, closed with its reader.
        TurborelConnection opened = await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteOnAsync(opened, behavior | CommandBehavior.CloseConnection, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await opened.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Runs the command's query and gives its rows through a cursor that
    /// moves either way, before its first row (RULES.md D31). Granted
    /// <c>scroll</c>, the server's cursor moves; otherwise the rows are read
    /// whole and the cursor moves among them. Disposing it closes the cursor
    /// and destroys the statement it prepared. Forward-only readers stay the
    /// default.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The cursor.</returns>
    /// <exception cref="TurborelException">The statement's failure; SQLSTATE TB910 for a command not ready to run, of no connection, or of a statement that is no query.</exception>
    public async Task<TurborelScrollableCursor> ExecuteScrollableAsync(CancellationToken cancellationToken = default)
    {
        NativeConnection native = Ready(Connection ?? throw Misuse.Of("[DESIGN] a scrollable cursor needs the command's connection"));
        if (CommandType != CommandType.Text)
        {
            throw Misuse.Of($"[DESIGN] a command of turborel's is a statement's text, not {CommandType}");
        }

        await native.DropLetGoAsync(cancellationToken).ConfigureAwait(false);
        PreparedStatement statement = await native.PrepareAsync(CommandText, cancellationToken).ConfigureAwait(false);
        try
        {
            return statement.Columns.Count == 0
                ? throw Misuse.Of("[DESIGN] a scrollable cursor is of a query, and the statement has no columns")
                : await TurborelScrollableCursor.OpenAsync(native, statement, Parameters.Values(statement), cancellationToken).ConfigureAwait(false);
        }
        catch (TurborelException) when (!native.IsLost)
        {
            await native.DeallocateAsync(statement, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Runs the command's query and gives its rows through a cursor that moves either way, waiting as <see cref="ExecuteScrollableAsync"/> does.</summary>
    /// <returns>The cursor.</returns>
    public TurborelScrollableCursor ExecuteScrollable() => ExecuteScrollableAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Gets or sets the data source a command made by it opens its connection from, as it runs with no connection.</summary>
    internal TurborelDataSource? Source { get; set; }

    // Runs the statement on a connection, reading its rows as they come.
    private async Task<TurborelDataReader> ExecuteOnAsync(TurborelConnection connection, CommandBehavior behavior, CancellationToken cancellationToken)
    {
        NativeConnection native = Ready(connection);
        if (CommandType != CommandType.Text)
        {
            throw Misuse.Of($"[DESIGN] a command of turborel's is a statement's text, not {CommandType}");
        }

        // Until the statement's first reply comes, a cursor's first rows
        // among them, the time runs.
        // Its Cancel cancels the statement while it runs, until its reader
        // closes, and nothing after (RULES.md D38).
        native.BeginRun(this);
        try
        {
            using var timer = new StatementTimer(native, CommandTimeout);
            ReaderResults results = await RunAsync(native, cancellationToken).ConfigureAwait(false);
            return new TurborelDataReader(connection, results, behavior.HasFlag(CommandBehavior.CloseConnection)) { Ended = () => native.EndRun(this) };
        }
        catch
        {
            native.EndRun(this);
            throw;
        }
    }

    /// <summary>Runs the statement and reads its rows as they come.</summary>
    /// <param name="behavior">How the reader behaves.</param>
    /// <returns>The reader.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The reader is given to the caller, who disposes it.")]
    public new TurborelDataReader ExecuteReader(CommandBehavior behavior = CommandBehavior.Default) =>
        ExecuteReaderAsync(behavior, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Cancels the statement running, from another thread, over a connection of its own.</summary>
    public override void Cancel() => Connection?.Native?.TryCancel(this)?.GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override DbParameter CreateDbParameter() => new TurborelParameter();

    /// <inheritdoc/>
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken) =>
        await ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc/>
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteReader(behavior);

    // The open connection the command runs on, ready for it.
    private NativeConnection Ready(TurborelConnection connection)
    {
        NativeConnection native = connection.Opened();
        if (connection.Reader is not null)
        {
            throw Misuse.Of("[DESIGN] a reader is open on the connection: close it first");
        }

        if (Transaction is not null && Transaction != connection.Transaction)
        {
            throw Misuse.Of("[DESIGN] the command's transaction is not its connection's");
        }

        return native;
    }

    // Runs the statement: directly, if it has no parameters and is not
    // prepared; else prepared, a query's cursor opened.
    private async Task<ReaderResults> RunAsync(NativeConnection native, CancellationToken cancellationToken)
    {
        await native.DropLetGoAsync(cancellationToken).ConfigureAwait(false);
        PreparedStatement? kept = await KeptAsync(native, cancellationToken).ConfigureAwait(false);
        if (kept is null && Parameters.Count == 0)
        {
            return new StatementResults(native, await native.BeginQueryAsync(CommandText, cancellationToken).ConfigureAwait(false));
        }

        bool own = kept is null;
        PreparedStatement statement = kept ?? await native.PrepareAsync(CommandText, cancellationToken).ConfigureAwait(false);
        try
        {
            if (statement.Columns.Count == 0)
            {
                Outcome done = await native.ExecuteAsync(statement, Parameters.Values(statement), cancellationToken).ConfigureAwait(false);
                if (own)
                {
                    await native.DeallocateAsync(statement, cancellationToken).ConfigureAwait(false);
                }

                return new StatementResults(native, ((DoneOutcome)done).Completion);
            }

            await native.BeginCursorAsync(statement, Parameters.Values(statement), FetchRows, cancellationToken).ConfigureAwait(false);
            var cursor = new StatementResults(native, statement, FetchRows, own);
            await cursor.PrimeAsync(cancellationToken).ConfigureAwait(false);
            if (cursor.FirstRow is { } row)
            {
                Parameters.SetOutputs(statement, row);
            }

            return cursor;
        }
        catch (TurborelException) when (own && !native.IsLost)
        {
            await native.DeallocateAsync(statement, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    // The statement the command keeps prepared on this session, prepared
    // again if the session was renewed; none if it prepares none.
    private async Task<PreparedStatement?> KeptAsync(NativeConnection native, CancellationToken cancellationToken)
    {
        if (!_prepares)
        {
            return null;
        }

        if (_kept is { } kept && ReferenceEquals(kept.On, native) && kept.Renewals == native.Renewals)
        {
            return kept.Statement;
        }

        PreparedStatement statement = await native.PrepareAsync(CommandText, cancellationToken).ConfigureAwait(false);
        _kept = (statement, native, native.Renewals);
        native.Keep(statement, this);
        return statement;
    }

    // Lets go of the statement kept, deallocated before its session next
    // prepares, executes or queries (RULES.md D37).
    private void Unprepare()
    {
        if (_kept is { } kept)
        {
            kept.On.Forget(kept.Statement);
        }

        (_kept, _prepares) = (null, false);
    }

    /// <summary>Lets go of the statement the command keeps prepared, deallocated before its connection next prepares, executes or queries (RULES.md D37).</summary>
    /// <param name="disposing">Whether it is disposed, not finalized.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Unprepare();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Lets go of the statement the command keeps prepared, and deallocates
    /// it, and any other its connection's commands let go of, at once, unless
    /// a reader is open on the connection, which leaves them to its next
    /// prepare, execute or query (RULES.md D37).
    /// </summary>
    /// <returns>The task.</returns>
    public override async ValueTask DisposeAsync()
    {
        NativeConnection? on = _kept?.On;
        Unprepare();
        if (on is { IsLost: false } && Connection is { Reader: null } connection && ReferenceEquals(connection.Native, on))
        {
            await on.DropLetGoAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }
}
