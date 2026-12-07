// The server statements the standard API's objects prepare, released as
// the program lets go of them (RULES.md D37): a statement its owner let go
// of, or one whose owner the garbage collector reclaimed undisposed, is
// deallocated before the connection next prepares, executes or queries,
// whoever asks, so a long-lived
// connection never gathers the SERVER.MAX_STATEMENTS that would have the
// server refuse the next Prepare with TB918.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Protocol;

namespace Turborel.Data.Session;

/// <content>The statements of the standard API's objects, released as they are let go of.</content>
public sealed partial class NativeConnection
{
    // Each statement an object keeps prepared, its owner held weakly, and
    // whether a cursor of it may be open, with the session's renewals then.
    private readonly List<(PreparedStatement Statement, WeakReference<object> Owner, bool Cursor, ulong Renewals)> _kept = [];

    // Each statement let go of, to be deallocated before the connection
    // next prepares, executes or queries.
    private readonly List<(PreparedStatement Statement, bool Cursor, ulong Renewals)> _letGo = [];

    /// <summary>Notes <paramref name="statement"/> as kept by <paramref name="owner"/>, released once it lets go, or once it is reclaimed undisposed.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="owner">What keeps it, as a command or a cursor.</param>
    /// <param name="cursor">Whether a cursor of it may be open when it is let go.</param>
    internal void Keep(PreparedStatement statement, object owner, bool cursor = false)
    {
        // An owner keeps one statement: one it kept before, of an earlier
        // session, is gone already.
        _ = _kept.RemoveAll(k => k.Owner.TryGetTarget(out object? held) && ReferenceEquals(held, owner));
        _kept.Add((statement, new WeakReference<object>(owner), cursor, Renewals));
    }

    /// <summary>Lets go of <paramref name="statement"/>, which its owner kept: it is deallocated before the connection next prepares, executes or queries, unless the session was renewed since, which destroyed it.</summary>
    /// <param name="statement">The statement.</param>
    internal void Forget(PreparedStatement statement)
    {
        int at = _kept.FindIndex(k => ReferenceEquals(k.Statement, statement));
        if (at >= 0)
        {
            (PreparedStatement kept, _, bool cursor, ulong renewals) = _kept[at];
            _kept.RemoveAt(at);
            _letGo.Add((kept, cursor, renewals));
        }
    }

    /// <summary>Notes <paramref name="statement"/>, let go of, as deallocated already by its owner.</summary>
    /// <param name="statement">The statement.</param>
    internal void Released(PreparedStatement statement) =>
        _ = _letGo.RemoveAll(g => ReferenceEquals(g.Statement, statement));

    /// <summary>
    /// Deallocates each statement let go of, and each whose owner was
    /// reclaimed without letting go, a cursor of it closed first; one of an
    /// earlier session is gone already. A refusal of one is passed over, as
    /// nothing more is owed it.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait, losing the connection.</param>
    /// <returns>The task.</returns>
    internal async Task DropLetGoAsync(CancellationToken cancellationToken)
    {
        for (int at = _kept.Count - 1; at >= 0; at--)
        {
            if (!_kept[at].Owner.TryGetTarget(out _))
            {
                (PreparedStatement statement, _, bool cursor, ulong renewals) = _kept[at];
                _kept.RemoveAt(at);
                _letGo.Add((statement, cursor, renewals));
            }
        }

        while (_letGo.Count > 0 && !IsLost)
        {
            (PreparedStatement statement, bool cursor, ulong renewals) = _letGo[^1];
            _letGo.RemoveAt(_letGo.Count - 1);
            if (renewals != Renewals)
            {
                continue;
            }

            if (cursor)
            {
                await PassedOverAsync(new Request.Close(new StatementCursor(statement.Number)), cancellationToken).ConfigureAwait(false);
            }

            await PassedOverAsync(new Request.Deallocate(statement.Number), cancellationToken).ConfigureAwait(false);
        }
    }

    // Sends a Close or a Deallocate and reads its Complete, a refusal of it
    // that keeps the connection passed over.
    private async Task PassedOverAsync(Request request, CancellationToken cancellationToken)
    {
        await SendAsync(request, cancellationToken).ConfigureAwait(false);
        try
        {
            _ = await CompletionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (TurborelException) when (!IsLost)
        {
            // Not open, or no more: nothing is left to release.
        }
    }
}
