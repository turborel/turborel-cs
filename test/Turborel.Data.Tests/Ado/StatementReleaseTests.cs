// A command's server statement released as the program lets go of it
// (RULES.md D37) [CLIENT Prepared statements] [PROTOCOL Deallocate 'D']:
// DisposeAsync deallocates it at once; Dispose, or a new text, before the
// connection's next command; a command the garbage collector reclaimed
// undisposed, before the next command too.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Turborel.Data.Protocol;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Ado;

/// <summary>Tests of a command's server statement released.</summary>
public sealed class StatementReleaseTests
{
    /// <summary>
    /// A prepared command's statement is deallocated by DisposeAsync at once;
    /// by Dispose, or a new text, before the connection's next command; and,
    /// its command reclaimed undisposed, before the next command too.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[PROTOCOL Deallocate 'D']")]
    [Verifies("[DESIGN] D37")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1849:Call async methods when in an async method",
        Justification = "The standard API's synchronous Dispose is tested beside DisposeAsync (RULES.md D15).")]
    public async Task ACommandsStatementIsReleasedAsItIsLetGo()
    {
        var kinds = new List<char>();
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            uint prepared = 0;
            while (true)
            {
                (byte kind, _) = await peer.ReadAsync();
                kinds.Add((char)kind);
                await (kind switch
                {
                    RequestKinds.Terminate => Task.CompletedTask,
                    RequestKinds.Prepare => peer.WriteAsync('P', Replies.Prepared(prepared++, [])),
                    _ => peer.WriteAsync('K', Replies.Complete()),
                });
                if (kind == RequestKinds.Terminate)
                {
                    return;
                }
            }
        });
        await using var connection = new TurborelConnection(AdoServer.Of(server.Port));
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using (TurborelCommand first = Prepared(connection))
        {
            await first.PrepareAsync(TestContext.Current.CancellationToken);
        }

        TurborelCommand second = Prepared(connection);
        await second.PrepareAsync(TestContext.Current.CancellationToken);
        second.Dispose();
        PrepareUndisposed(connection);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        await using (TurborelCommand last = Prepared(connection))
        {
            await last.PrepareAsync(TestContext.Current.CancellationToken);
            last.CommandText = "DELETE FROM U";
            await last.PrepareAsync(TestContext.Current.CancellationToken);
        }

        await connection.CloseAsync();
        await server.PlayedAsync();
        Assert.Equal("PDPDPDPDPDX", string.Concat(kinds));
    }

    /// <summary>A statement let go of is deallocated before the connection next queries, whoever asks, as a transaction's Commit does, with no command run.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[DESIGN] D37")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1849:Call async methods when in an async method",
        Justification = "The standard API's synchronous Dispose is the way of letting go tested.")]
    public async Task ACommitReleasesAStatementLetGo()
    {
        var kinds = new List<char>();
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            while (true)
            {
                (byte kind, _) = await peer.ReadAsync();
                kinds.Add((char)kind);
                if (kind == RequestKinds.Terminate)
                {
                    return;
                }

                await (kind == RequestKinds.Prepare ? peer.WriteAsync('P', Replies.Prepared(0, [])) : peer.WriteAsync('K', Replies.Complete()));
            }
        });
        await using var connection = new TurborelConnection(AdoServer.Of(server.Port));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = (TurborelTransaction)await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        TurborelCommand command = Prepared(connection);
        await command.PrepareAsync(TestContext.Current.CancellationToken);
        command.Dispose();
        await transaction.CommitAsync(TestContext.Current.CancellationToken);
        await connection.CloseAsync();
        await server.PlayedAsync();
        Assert.Equal("PDQX", string.Concat(kinds));
    }

    // A command of the connection, its statement to be prepared.
    private static TurborelCommand Prepared(TurborelConnection connection)
    {
        TurborelCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM T";
        return command;
    }

    // Prepares a command and lets it go undisposed, out of reach as this returns.
    [MethodImpl(MethodImplOptions.NoInlining)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The command is let go undisposed on purpose, as a program may.")]
    private static void PrepareUndisposed(TurborelConnection connection) => Prepared(connection).Prepare();
}
