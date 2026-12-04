// The end of a connection [PROTOCOL The end of a connection]: the server's
// last reply read before the end of the stream, whatever the client sent
// behind it; a Terminate with requests pipelined behind it ends cleanly,
// and an Error that fails the connection is given as the server sent it,
// to the request it answers and to every one after.

using System;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of how the server's end of a connection is read.</summary>
public sealed class EndingTests
{
    private static readonly ConnectOptions Quick = new() { Timeouts = new Timeouts(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)) };

    /// <summary>A Terminate with a query pipelined behind it ends with the stream, the query unanswered and the Terminate not failing.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL The end of a connection]")]
    [Verifies("[PROTOCOL Terminate 'X']")]
    public async Task TerminateWithRequestsBehindItEnds()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        NativeConnection c = await ConnectAsync(server);
        await c.WriteFramesAsync([Wire.Encode(new Request.Terminate()), Wire.Encode(new Request.Query("VALUES 1", Ends: true, []))], TestContext.Current.CancellationToken);
        await c.EndedAsync(TestContext.Current.CancellationToken);
        Assert.True(c.IsLost);
        await server.PlayedAsync();
    }

    /// <summary>
    /// An Error that fails the connection, with requests pipelined behind
    /// it the server never reads, is given as the server sent it, not as
    /// 08006, by the pipeline and by every request after; the requests
    /// before it are answered.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL The end of a connection]")]
    [Verifies("[CLIENT Pipelines]")]
    public async Task AFatalErrorBeforePipelinedRequestsIsTheServers()
    {
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('K', Replies.Complete());
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('E', Replies.Error(-919, TurborelException.NotRetried));
        });
        await using NativeConnection c = await ConnectAsync(server);
        Pipeline pipeline = c.Pipeline().Query("A").Query("B").Query("C").Query("D");
        TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() => pipeline.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal((-919, TurborelException.NotRetried, true), (failed.SqlCode, failed.SqlState, c.IsLost));
        TurborelException after = await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("E", TestContext.Current.CancellationToken));
        Assert.Equal(TurborelException.NotRetried, after.SqlState);
        await server.PlayedAsync();
    }

    /// <summary>A refusal before Hello, the Hello unread behind it, is read and given before the end of the stream.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL The end of a connection]")]
    [Verifies("[PROTOCOL Opening a connection]")]
    public async Task ARefusalBeforeHelloIsRead()
    {
        await using var server = FakeServer.Start(peer => peer.WriteAsync('E', Replies.Error(-919, "08004")));
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => ConnectAsync(server));
        Assert.Equal("08004", refused.SqlState);
        await server.PlayedAsync();
    }

    private static Task<NativeConnection> ConnectAsync(FakeServer server) =>
        NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", server.Port), "ann", new TrustMechanism(), Quick, TestContext.Current.CancellationToken);
}
