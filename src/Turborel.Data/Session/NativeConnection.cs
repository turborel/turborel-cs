// A connection to a server over the native protocol: one session of the
// server's [CLIENT Connecting]. It opens over a target, TCP, a local socket
// or pipe, or TLS, or over a stream the program opened; logs in by a
// mechanism, Challenge by Answer until Ready [PROTOCOL Opening a
// connection]; and ends by Terminate. Every failure is a TurborelException,
// and one that loses the connection leaves it taking no more.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Tls;
using Turborel.Data.Transport;

namespace Turborel.Data.Session;

/// <summary>A connection to a turborel server: one session of the server's.</summary>
public sealed partial class NativeConnection : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly bool _bounded;
    private readonly bool _settable;
    private readonly Told _told = new();
    private TurborelException? _lost;

    // How many transactions have ended on the session, so a cursor opened
    // in one that has ended is known as left open (D33).
    private ulong _transactionsEnded;

    // Each cursor opened and not known closed, of its statement and number,
    // with the count of transactions ended as it was opened, and whether it
    // is scrollable, which stays open past its last row.
    private readonly Dictionary<(uint Statement, uint Cursor), (ulong Ended, bool Scrollable)> _opened = [];

    private NativeConnection(Stream stream, Target? target, bool bounded, bool settable = true)
    {
        _stream = stream;
        Target = target;
        _bounded = bounded;
        _settable = settable;
    }

    /// <summary>Gets the session's authorization identifier, as Ready told it.</summary>
    public string Authorization { get; private set; } = string.Empty;

    /// <summary>Gets the server's product, as <c>turborel 0.1.0</c>.</summary>
    public string Server { get; private set; } = string.Empty;

    /// <summary>Gets where the connection reached its server; null of a stream the program gave.</summary>
    public Target? Target { get; }

    /// <summary>Gets the capabilities granted, in the order of the protocol's table.</summary>
    public IReadOnlyList<string> Granted => _told.Granted;

    /// <summary>Gets the session's settings, and what else the server tells by Status, as it last told them.</summary>
    public IReadOnlyDictionary<string, string> Settings => _told.Settings;

    /// <summary>Gets a value indicating whether the connection is lost: it takes no more.</summary>
    public bool IsLost => _lost is not null;

    /// <summary>Gets a value indicating whether the session's transaction is active, as the server said after the last statement.</summary>
    public bool InTransaction
    {
        get;
        private set
        {
            if (field && !value)
            {
                _transactionsEnded++;
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether each statement is its own
    /// transaction: the server commits it once it succeeds, or rolls it back
    /// if it fails, within the request, so no COMMIT is sent. Off as a
    /// connection opens: a transaction begins with the first statement and
    /// lasts until COMMIT or ROLLBACK [CLIENT Running statements].
    /// </summary>
    public bool Autocommit { get; set; }

    /// <summary>Gets the SQLSTATE of the warning the last statement completed with, if it did: of a query too, once all its rows were read.</summary>
    public string? Warning { get; private set; }

    /// <summary>Gets or sets the longest reply's body taken, 16 MiB unless the program says; a longer one loses the connection.</summary>
    /// <exception cref="TurborelException">SQLSTATE TB910 for a length longer than .NET's longest array.</exception>
    public uint MaxBody
    {
        get;
        set => field = value <= Array.MaxLength - FrameHeader.Size
            ? value
            : throw Misuse.Of(System.FormattableString.Invariant($"[DESIGN] a body is at most {Array.MaxLength - FrameHeader.Size} bytes, the longest array .NET holds"));
    } = FrameHeader.MaxBody;

    /// <summary>Gets what cancels the statement this connection runs, from another thread; null of a stream the program gave.</summary>
    public Canceller? Canceller => Target is null ? null : new Canceller(Target, Key);

    /// <summary>Gets how long each read or write waits after the login; null for no limit.</summary>
    public TimeSpan? ReadTimeout { get; private set; }

    /// <summary>Connects to <paramref name="target"/> as <paramref name="user"/>, proved by <paramref name="mechanism"/>.</summary>
    /// <param name="target">Where the server is.</param>
    /// <param name="user">The user, read by the server as an identifier.</param>
    /// <param name="mechanism">What proves the user.</param>
    /// <param name="options">What it asks for and how long it waits; the defaults if null.</param>
    /// <param name="cancellationToken">Cancels the connecting.</param>
    /// <returns>The connection, logged in.</returns>
    /// <exception cref="TurborelException">
    /// SQLSTATE 28000 before anything is sent for a secret mechanism over plain
    /// TCP; the server's refusal; a connection failure, 08006, if none is made in time.
    /// </exception>
    public static async Task<NativeConnection> ConnectAsync(
        Target target,
        string user,
        Mechanism mechanism,
        ConnectOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Misuse.ThrowIfNull(target);
        Misuse.ThrowIfNull(mechanism);
        options ??= ConnectOptions.Default;
        RefuseUnbounded(options.Offer);
        if (target.IsPlainTcp)
        {
            RefuseInTheClear(mechanism);
        }

        (Stream stream, TlsChannel? channel) = await target.OpenAsync(options.Timeouts.Connect, cancellationToken).ConfigureAwait(false);
        if (channel is not null)
        {
            mechanism.Bind(channel);
        }

        var connection = new NativeConnection(stream, target, target.BoundsReads);
        await connection.LogInAsync((user, mechanism), options, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Logs in over a stream already opened to <paramref name="target"/>, as settings open one.</summary>
    /// <param name="target">Where the stream reaches.</param>
    /// <param name="opened">The stream, and its TLS channel if any.</param>
    /// <param name="login">The user, and what proves the user.</param>
    /// <param name="options">What it asks for and how long it waits.</param>
    /// <param name="cancellationToken">Cancels the login.</param>
    /// <returns>The connection, logged in.</returns>
    internal static async Task<NativeConnection> LogInOverAsync(
        Target target,
        (Stream Stream, TlsChannel? Channel) opened,
        (string User, Mechanism Mechanism) login,
        ConnectOptions options,
        CancellationToken cancellationToken)
    {
        if (opened.Channel is not null)
        {
            login.Mechanism.Bind(opened.Channel);
        }

        var connection = new NativeConnection(opened.Stream, target, target.BoundsReads);
        await connection.LogInAsync(login, options, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// Opens a connection over <paramref name="stream"/>, as the program opened it.
    /// The program answers for whether it keeps a secret mechanism's bytes
    /// private, and binds a TLS stream to the mechanism first, by
    /// <see cref="Mechanism.Bind"/>; the stream's waits are its own.
    /// </summary>
    /// <param name="stream">The stream to the server.</param>
    /// <param name="user">The user.</param>
    /// <param name="mechanism">What proves the user.</param>
    /// <param name="offer">What it asks for; the default if null.</param>
    /// <param name="cancellationToken">Cancels the opening.</param>
    /// <returns>The connection, logged in.</returns>
    /// <exception cref="TurborelException">The server's refusal; a connection failure.</exception>
    public static async Task<NativeConnection> OpenAsync(
        Stream stream,
        string user,
        Mechanism mechanism,
        Offer? offer = null,
        CancellationToken cancellationToken = default)
    {
        Misuse.ThrowIfNull(stream);
        Misuse.ThrowIfNull(mechanism);
        var connection = new NativeConnection(stream, null, bounded: false, settable: false);
        var options = new ConnectOptions { Offer = offer ?? Offer.Default, Timeouts = new Timeouts(null, null) };
        await connection.LogInAsync((user, mechanism), options, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// Opens a connection over <paramref name="stream"/>, as the program opened
    /// it, its waits bounded as <paramref name="options"/>' timeouts say:
    /// each step of the login by the connect timeout, each after by the read
    /// timeout, Terminate's answer by the read timeout, else 60 seconds; and
    /// <see cref="SetReadTimeout"/> changes it, as of a connection the driver
    /// makes. As turborel-client's <c>open_within</c>, any stream is bounded
    /// so, its reads and writes cancelled once their time runs out.
    /// </summary>
    /// <param name="stream">The stream to the server.</param>
    /// <param name="user">The user.</param>
    /// <param name="mechanism">What proves the user.</param>
    /// <param name="options">What it asks for and how long it waits; the defaults if null.</param>
    /// <param name="cancellationToken">Cancels the opening.</param>
    /// <returns>The connection, logged in.</returns>
    /// <exception cref="TurborelException">The server's refusal; a connection failure, as when a wait runs out.</exception>
    public static async Task<NativeConnection> OpenWithinAsync(
        Stream stream,
        string user,
        Mechanism mechanism,
        ConnectOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Misuse.ThrowIfNull(stream);
        Misuse.ThrowIfNull(mechanism);
        var connection = new NativeConnection(stream, null, bounded: true);
        await connection.LogInAsync((user, mechanism), options ?? ConnectOptions.Default, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>The value of the setting <paramref name="name"/> as the server last told it, with no round trip.</summary>
    /// <param name="name">The setting's name, as SESSION.TIME_ZONE.</param>
    /// <returns>Its value, as SQL writes it; null if the server never told it.</returns>
    public string? Setting(string name) => _told.Settings.TryGetValue(name, out string? value) ? value : null;

    /// <summary>Whether <paramref name="capability"/> was granted.</summary>
    /// <param name="capability">The capability's name.</param>
    /// <returns>Whether it was.</returns>
    public bool Has(string capability) => _told.Has(capability);

    /// <summary>
    /// Sets how long each read or write waits from now on; null for no limit.
    /// Of a Windows named pipe, which takes no time limit, it is kept and
    /// bounds nothing, as turborel-client's pipe keeps it.
    /// </summary>
    /// <param name="within">The limit.</param>
    /// <exception cref="TurborelException">A connection failure for a stream the program gave, which its maker bounds.</exception>
    public void SetReadTimeout(TimeSpan? within)
    {
        ReadTimeout = _settable ? within : throw ConnectionFailure.Of("[DESIGN] a stream given to open is bounded by its maker");
    }

    /// <summary>Ends the session, its transaction as SESSION.COMMIT_AT_END says, and the connection.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task.</returns>
    /// <exception cref="TurborelException">
    /// A failing commit's failure, as 40002, which the server sends before it
    /// closes; a connection failure if the server does not close within the
    /// read timeout, else 60 seconds.
    /// </exception>
    public async Task TerminateAsync(CancellationToken cancellationToken = default)
    {
        await SendAsync(new Request.Terminate(), cancellationToken).ConfigureAwait(false);
        await EndedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads, after Terminate is sent, the server's last replies to the end
    /// of the stream, as the server ends every connection [PROTOCOL The end
    /// of a connection]: a request sent after it is answered by nothing,
    /// and a failure the server sends before it closes is given.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task.</returns>
    /// <exception cref="TurborelException">As <see cref="TerminateAsync"/>'s, but its sending's.</exception>
    internal async Task EndedAsync(CancellationToken cancellationToken)
    {
        TimeSpan? within = _bounded ? ReadTimeout ?? Timeouts.TerminateWithin : null;
        Reply? last = await Waits.Within("receive", within, LastReplyAsync, cancellationToken).ConfigureAwait(false);
        if (last is Reply.Error refused)
        {
            _ = Lose(refused.Failure.ToException());
            await EndOfStreamAsync(cancellationToken).ConfigureAwait(false);
        }

        await ClosedAsync().ConfigureAwait(false);
        _ = last switch
        {
            null => true,
            Reply.Error error => throw error.Failure.ToException(),
            _ => throw ConnectionFailure.Of("[DESIGN] the server answered Terminate"),
        };
    }

    /// <summary>
    /// Closes the connection, committing nothing: a copy under way abandoned
    /// and a transaction open rolled back, whatever SESSION.COMMIT_AT_END
    /// says, then the session ended by <see cref="TerminateAsync"/>, as
    /// ADO.NET's Close rolls back pending work (RULES.md D25).
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task.</returns>
    /// <exception cref="TurborelException">
    /// The ROLLBACK's failure, the connection kept, nothing ended; else as
    /// <see cref="TerminateAsync"/>'s.
    /// </exception>
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        await RolledBackAsync(cancellationToken).ConfigureAwait(false);
        await TerminateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends the connection: of one not lost, closed as
    /// <see cref="CloseAsync"/> closes it, a failure ignored; then its
    /// stream closed.
    /// </summary>
    /// <returns>The task.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_lost is null)
        {
            try
            {
                await CloseAsync().ConfigureAwait(false);
            }
            catch (TurborelException)
            {
                // Closed all the same: a session that fails as it ends is gone.
            }
        }

        await ClosedAsync().ConfigureAwait(false);
    }

    // Abandons a copy under way and rolls back a transaction open, so ending
    // the session commits nothing, whatever SESSION.COMMIT_AT_END says.
    private async Task RolledBackAsync(CancellationToken cancellationToken)
    {
        if (_lost is not null)
        {
            return;
        }

        if (Copying)
        {
            await SendAsync(new Request.CopyEnd(Abandon: true), cancellationToken).ConfigureAwait(false);
            Copying = false;
            _ = await CompletionAsync(cancellationToken).ConfigureAwait(false);
        }

        if (InTransaction)
        {
            _ = await QueryAsync("ROLLBACK", cancellationToken).ConfigureAwait(false);
        }
    }

    // The stream closed, the connection taking no more.
    private async Task ClosedAsync()
    {
        _lost ??= ConnectionFailure.Of("[DESIGN] the connection is closed");
        await _stream.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override string ToString() => $"NativeConnection({Target}, {Authorization}, lost {IsLost})";

    /// <summary>Gets the cancel key Ready gave, for tests alone: a program never sees it.</summary>
    internal ReadOnlyMemory<byte> Key { get; private set; }

    /// <summary>Fails before anything is sent if <paramref name="capability"/> was not granted.</summary>
    /// <param name="capability">The capability a method needs.</param>
    /// <exception cref="TurborelException">A connection failure, as the server would fail it, saying which.</exception>
    internal void Needs(string capability)
    {
        if (!_told.Has(capability))
        {
            throw ConnectionFailure.Of($"[DESIGN] the server did not grant {capability}, which this needs");
        }
    }

    /// <summary>Gets or sets what is done once the server answers TBS01, as settings that made the connection note its host gone.</summary>
    internal Action? Gone { get; set; }

    /// <summary>
    /// Refuses an offer whose connection attributes are past the protocol's
    /// bounds, SQLSTATE 08001, before any connection is made, as the server
    /// would fail the connection of its Hello (RULES.md D30).
    /// </summary>
    /// <param name="offer">The offer.</param>
    /// <exception cref="TurborelException">SQLCODE -919, SQLSTATE 08001, if they are past them.</exception>
    internal static void RefuseUnbounded(Offer offer)
    {
        if (!Request.AttributesBounded(offer.Attributes))
        {
            throw new TurborelException(-919, "08001", Request.Unbounded("connection"));
        }
    }

    /// <summary>Refuses a secret mechanism over plain TCP, SQLSTATE 28000, as the server refuses it.</summary>
    /// <param name="mechanism">The mechanism.</param>
    /// <exception cref="TurborelException">SQLSTATE 28000 if it is secret.</exception>
    internal static void RefuseInTheClear(Mechanism mechanism)
    {
        if (mechanism.IsSecret)
        {
            throw ScramFailure.Credentials(
                $"[DESIGN] {mechanism.Name} is sent only over TLS, a Unix socket or a named pipe, never over plain TCP");
        }
    }
}
