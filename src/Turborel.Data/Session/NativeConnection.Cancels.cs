// Cancels kept to the statement they mean (RULES.md D38) [PROTOCOL Cancel
// 'Z']: a Cancel names the session's key alone, and the server cancels
// whatever statement the session runs as it arrives, so a late one would
// cancel the next. A time limit's or a command's Cancel is sent only while
// the run it means is under way, checked under the lock that ends it, and
// no request is written while a Cancel is in flight: once its connection
// has closed, the server has acted on it, and a session idle then cancels
// nothing.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Turborel.Data.Session;

/// <content>Cancels kept to the statement they mean.</content>
public sealed partial class NativeConnection
{
    private readonly object _cancelGate = new();

    // The runs a Cancel may mean now, as a command's or a time limit's.
    private readonly HashSet<object> _runs = [];

    // Each Cancel sent and not known ended.
    private readonly List<Task> _cancels = [];

    /// <summary>Notes <paramref name="run"/>, a command's or a time limit's, as under way: a Cancel of it may be sent until it ends.</summary>
    /// <param name="run">The run.</param>
    internal void BeginRun(object run)
    {
        lock (_cancelGate)
        {
            _ = _runs.Add(run);
        }
    }

    /// <summary>Notes <paramref name="run"/> as ended: no Cancel of it is sent after.</summary>
    /// <param name="run">The run.</param>
    internal void EndRun(object run)
    {
        lock (_cancelGate)
        {
            _ = _runs.Remove(run);
        }
    }

    /// <summary>Cancels <paramref name="run"/>'s statement if the run is under way, over a connection of its own; nothing if it has ended.</summary>
    /// <param name="run">The run.</param>
    /// <returns>The Cancel sent, or null if none was.</returns>
    internal Task? TryCancel(object run)
    {
        if (Canceller is not { } canceller)
        {
            return null;
        }

        lock (_cancelGate)
        {
            if (!_runs.Contains(run))
            {
                return null;
            }

            Task sent = canceller.SendAsync(null, default);
            _cancels.Add(sent);
            return sent;
        }
    }

    /// <summary>Notes a Cancel the program sent, so no request is written until it has ended.</summary>
    /// <param name="sent">The Cancel.</param>
    internal void Track(Task sent)
    {
        lock (_cancelGate)
        {
            _cancels.Add(sent);
        }
    }

    // Waits for each Cancel in flight to end, its connection closed, so it
    // cancels no request written after; a Cancel that failed is passed
    // over, as the program saw its failure.
    private async Task CancelsEndedAsync()
    {
        Task[] pending;
        lock (_cancelGate)
        {
            _ = _cancels.RemoveAll(t => t.IsCompleted);
            pending = [.. _cancels];
        }

        foreach (Task cancel in pending)
        {
            try
            {
                await cancel.ConfigureAwait(false);
            }
            catch (Exception e) when (e is TurborelException or OperationCanceledException)
            {
                // Ended all the same.
            }
        }
    }
}
