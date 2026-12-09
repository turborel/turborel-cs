// Cancelling a connection's running statement from another thread
// [PROTOCOL Cancel 'Z'] [CLIENT Running statements]: a new connection to
// the same server, whose first and only message is Cancel with the key the
// first's Ready gave; the server closes it, saying nothing, and the
// statement fails with SQLCODE -920. A cancel gives up after 10 seconds,
// or a limit of the program's, so a server that hangs leaves the thread free.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Protocol;
using Turborel.Data.Transport;

namespace Turborel.Data.Session;

/// <summary>What cancels the statement a connection runs, from any thread.</summary>
public sealed class Canceller
{
    /// <summary>How long a cancel waits for the server, each step, unless told another [CLIENT Running statements].</summary>
    public static readonly TimeSpan CancelWithin = TimeSpan.FromSeconds(10);

    private readonly Target _target;
    private readonly ReadOnlyMemory<byte> _key;
    private readonly NativeConnection? _owner;

    internal Canceller(Target target, ReadOnlyMemory<byte> key, NativeConnection? owner = null)
    {
        _target = target;
        _key = key;
        _owner = owner;
    }

    /// <summary>
    /// Cancels whatever statement its connection runs when the Cancel
    /// arrives, nothing if none runs. It names the session, not a
    /// statement, so a program calls it only while its own statement runs:
    /// called after, it cancels the next statement the connection runs, a
    /// pool's next borrower's among them. A command's or batch's
    /// <c>Cancel</c> is sent only while its own statement runs (RULES.md D38).
    /// </summary>
    /// <param name="within">How long each step waits; 10 seconds if null.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task.</returns>
    /// <exception cref="TurborelException">A connection failure if the server cannot be reached, or does not answer in time.</exception>
    public async Task CancelAsync(TimeSpan? within = null, CancellationToken cancellationToken = default)
    {
        // Its connection writes no request until this Cancel has ended, so
        // it cancels no statement begun after (RULES.md D38).
        Task sent = SendAsync(within, cancellationToken);
        _owner?.Track(sent);
        await sent.ConfigureAwait(false);
    }

    /// <summary>Sends the Cancel and waits for the server to close its connection, having acted on it.</summary>
    /// <param name="within">How long each step waits; 10 seconds if null.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task.</returns>
    internal async Task SendAsync(TimeSpan? within, CancellationToken cancellationToken)
    {
        TimeSpan limit = within ?? CancelWithin;
        (Stream stream, _) = await _target.OpenAsync(limit, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var w = new WireWriter();
            new Request.Cancel(_key).Encode(w);
            byte[] bytes = w.ToArray();
            await Waits.Within(
                "cancel",
                limit,
                async token =>
                {
                    await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                    await stream.FlushAsync(token).ConfigureAwait(false);
                    // The server closes it, saying nothing.
                    byte[] rest = new byte[1];
                    while (await stream.ReadAsync(rest, token).ConfigureAwait(false) > 0)
                    {
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public override string ToString() => "Canceller(..)";
}
