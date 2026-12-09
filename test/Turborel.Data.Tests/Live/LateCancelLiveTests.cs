// A late Cancel never cancels another statement, against a real turboreld
// (RULES.md R-TEST-8, D38) [CLIENT Running statements]: callers firing
// their command's Cancel at a random moment within 3 ms, not waiting for
// it, beside callers that never cancel, over a pool of two connections,
// and no innocent statement fails with TB920.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Live;

/// <summary>Live tests of Cancels kept to the statement they mean.</summary>
/// <param name="server">The live server.</param>
public sealed class LateCancelLiveTests(LiveServer server)
{
    /// <summary>How long the callers run.</summary>
    private static readonly TimeSpan Running = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Over a pool of two, callers that fire their command's Cancel at
    /// random within 3 ms, not waiting for it, run beside callers that never
    /// cancel; no statement of the latter ever fails with TB920, as a
    /// command's Cancel is sent only while its run is under way and its
    /// connection writes no request while a Cancel is in flight.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Running statements]")]
    [Verifies("[DESIGN] D38")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The statement's text is the test's own, of a table name the test makes.")]
    public async Task NoInnocentStatementIsCancelled()
    {
        server.Require();
        await using var source = TurborelDataSource.Create($"host=127.0.0.1:{LiveServer.Port};user=ann;tls_mode=disable;passfile=/nonexistent;pool_max=2");
        string t = Live.Table("WIDE");
        await using (TurborelConnection setup = await source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await using TurborelCommand make = setup.CreateCommand();
            make.CommandText = $"CREATE TABLE {t} (N INTEGER)";
            _ = await make.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            make.CommandText = $"INSERT INTO {t} VALUES {string.Join(", ", Enumerable.Range(1, 300).Select(n => $"({n})"))}";
            _ = await make.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        // Each statement reads 90,000 rows, a while a late Cancel could land in.
        var counts = new Counts($"SELECT COUNT(*) FROM {t} AS A, {t} AS B", Stopwatch.StartNew());
        await Task.WhenAll(Enumerable.Range(0, 8).Select(caller => Task.Run(() => CallAsync(source, counts, cancels: caller % 2 == 0), TestContext.Current.CancellationToken)));
        await Task.WhenAll(counts.Late);
        Assert.True(Volatile.Read(ref counts.Innocent) > 100, $"{counts.Innocent} innocent statements ran");
        Assert.Equal(0, Volatile.Read(ref counts.InnocentCancelled));
    }

    // One caller's statements, until the time runs out, each firing its
    // command's Cancel at a random moment if it cancels, not waiting for it,
    // as a timer's is: it may come after the statement has ended, the
    // connection back in the pool.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The statement's text is the test's own, of a table name the test makes.")]
    private static async Task CallAsync(TurborelDataSource source, Counts counts, bool cancels)
    {
        while (counts.Until.Elapsed < Running)
        {
            await using TurborelConnection connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
            await using TurborelCommand command = connection.CreateCommand();
            command.CommandText = counts.Counted;
            if (cancels)
            {
                int after = RandomNumberGenerator.GetInt32(0, 4);
                lock (counts.Late)
                {
                    counts.Late.Add(Task.Run(async () =>
                    {
                        await Task.Delay(after);
                        command.Cancel();
                    }));
                }
            }

            try
            {
                _ = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
            }
            catch (TurborelException e) when (e.SqlState == "TB920" && !cancels)
            {
                _ = Interlocked.Increment(ref counts.InnocentCancelled);
            }
            catch (TurborelException e) when (e.SqlState == "TB920")
            {
                // Its own statement cancelled, as it meant.
            }

            if (!cancels)
            {
                _ = Interlocked.Increment(ref counts.Innocent);
            }
        }
    }

    // What the callers share: the statement, the clock, the Cancels fired,
    // and the counts of innocent statements and of those cancelled.
    private sealed class Counts(string counted, Stopwatch until)
    {
        internal readonly List<Task> Late = [];
        internal long Innocent;
        internal long InnocentCancelled;

        internal string Counted { get; } = counted;

        internal Stopwatch Until { get; } = until;
    }
}
