// A late Cancel never cancels another statement (RULES.md D38) [PROTOCOL
// Cancel 'Z'] [CLIENT Running statements]: a command's Cancel after its run
// ended sends nothing; a run's Cancel is sent only while the run is under
// way; and no request is written while a Cancel is in flight, so the server
// has acted on it, the session idle, before the next statement begins.

using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Ado;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of Cancels kept to the statement they mean.</summary>
public sealed class LateCancelTests
{
    /// <summary>How long a server waits for a connection that must not come.</summary>
    private static readonly TimeSpan Unasked = TimeSpan.FromMilliseconds(300);

    /// <summary>A command's Cancel once its statement has ended, its reader closed, opens no connection and sends no Cancel.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Cancel 'Z']")]
    [Verifies("[CLIENT Running statements]")]
    [Verifies("[DESIGN] D38")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1849:Call async methods when in an async method",
        Justification = "ADO.NET's Cancel is synchronous alone.")]
    public async Task ACancelAfterTheRunSendsNothing()
    {
        bool cancelled = true;
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('K', Replies.Complete());
            Task<(TcpClient Client, FakeServer.Peer Peer)> cancel = peer.AcceptAsync();
            cancelled = await Task.WhenAny(cancel, Task.Delay(Unasked)) == cancel;
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        await using (var connection = new TurborelConnection(AdoServer.Of(server.Port)))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using TurborelCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM T";
            _ = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            command.Cancel();
        }

        await server.PlayedAsync();
        Assert.False(cancelled);
    }

    /// <summary>A run's Cancel is sent while the run is under way, and none once it has ended.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Cancel 'Z']")]
    [Verifies("[DESIGN] D38")]
    public async Task ARunIsCancelledOnlyWhileUnderWay()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            (TcpClient client, FakeServer.Peer cancel) = await peer.AcceptAsync();
            using (client)
            {
                Assert.Equal(RequestKinds.Cancel, (await cancel.ReadAsync()).Kind);
                await cancel.EndAsync();
            }

            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection c = await ConnectAsync(server);
        object run = new();
        Assert.Null(c.TryCancel(run));
        c.BeginRun(run);
        await c.TryCancel(run)!;
        c.EndRun(run);
        Assert.Null(c.TryCancel(run));
        await c.TerminateAsync(TestContext.Current.CancellationToken);
        await server.PlayedAsync();
    }

    /// <summary>No request is written while a Cancel is in flight: a query asked meanwhile reaches the server only once the Cancel's connection has closed.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Cancel 'Z']")]
    [Verifies("[DESIGN] D38")]
    public async Task NoRequestIsWrittenWhileACancelIsInFlight()
    {
        long cancelEnded = 0;
        long queryCame = 0;
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();

            // The query is read as soon as it comes, beside the Cancel.
            Task<long> query = Task.Run(async () =>
            {
                _ = await peer.ExpectAsync(RequestKinds.Query);
                return Stopwatch.GetTimestamp();
            });
            (TcpClient client, FakeServer.Peer cancel) = await peer.AcceptAsync();
            using (client)
            {
                _ = await cancel.ReadAsync();
                await Task.Delay(TimeSpan.FromMilliseconds(300));
                cancelEnded = Stopwatch.GetTimestamp();
                await cancel.EndAsync();
            }

            queryCame = await query;
            await peer.WriteAsync('K', Replies.Complete());
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection c = await ConnectAsync(server);
        Task cancelled = c.Canceller!.CancelAsync(cancellationToken: TestContext.Current.CancellationToken);
        _ = await c.QueryAsync("DELETE FROM T", TestContext.Current.CancellationToken);
        await cancelled;
        await c.TerminateAsync(TestContext.Current.CancellationToken);
        await server.PlayedAsync();
        Assert.True(queryCame >= cancelEnded, "the query was written while the Cancel was in flight");
    }

    private static Task<NativeConnection> ConnectAsync(FakeServer server) =>
        NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", server.Port), "ann", new TrustMechanism(), new ConnectOptions { Timeouts = new Timeouts(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)) }, TestContext.Current.CancellationToken);
}
