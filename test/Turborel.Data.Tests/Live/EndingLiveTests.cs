// The end of a connection against a real turboreld (RULES.md R-TEST-8)
// [PROTOCOL The end of a connection]: a Terminate with a query pipelined
// behind it ends cleanly; a malformed request with queries pipelined
// behind it fails the connection with the server's own Error, read before
// the end; and a server that takes TCP over TLS alone refuses a client in
// the clear with an Error, 08004, read before the end.

using System;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Live;

/// <summary>Live tests of the end of a connection.</summary>
/// <param name="server">The live server.</param>
public sealed class EndingLiveTests(LiveServer server)
{
    /// <summary>A Terminate with a query pipelined behind it ends with the stream, the query unanswered and the Terminate not failing.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL The end of a connection]")]
    [Verifies("[PROTOCOL Terminate 'X']")]
    public async Task TerminateWithRequestsBehindItEnds()
    {
        server.Require();
        NativeConnection c = await Live.ConnectAsync();
        await c.WriteFramesAsync([Wire.Encode(new Request.Terminate()), Wire.Encode(new Request.Query("VALUES 1", Ends: true, []))], TestContext.Current.CancellationToken);
        await c.EndedAsync(TestContext.Current.CancellationToken);
        Assert.True(c.IsLost);
    }

    /// <summary>
    /// A malformed request with queries pipelined behind it fails the
    /// connection with the server's Error, SQLCODE -919, read before the
    /// end of the stream, and every request after fails with it.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL The end of a connection]")]
    [Verifies("[PROTOCOL Requests]")]
    public async Task AMalformedRequestFailsWithTheServersError()
    {
        server.Require();
        await using NativeConnection c = await Live.ConnectAsync();
        byte[] query = Wire.Encode(new Request.Query("VALUES 1", Ends: true, []));
        await c.WriteFramesAsync([Wire.Frame('Q', [1, 2]), query, query], TestContext.Current.CancellationToken);
        TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() => c.QueryReplyAsync(TestContext.Current.CancellationToken));
        Assert.Equal((-919, "08006", true), (failed.SqlCode, failed.SqlState, c.IsLost));
        Assert.DoesNotContain("[DESIGN]", failed.Message, StringComparison.Ordinal);
        TurborelException after = await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("VALUES 1", TestContext.Current.CancellationToken));
        Assert.Equal(failed.Message, after.Message);
    }

    /// <summary>A server that takes TCP over TLS alone refuses a client in the clear with one Error, 08004, read before the end of the stream.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL The end of a connection]")]
    [Verifies("[PROTOCOL Opening a connection]")]
    public async Task ATlsOnlyServerRefusesAClientInTheClear()
    {
        int port = await server.TlsOnlyPortAsync();
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() =>
            NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", port), LiveServer.Owner, new TrustMechanism(), null, TestContext.Current.CancellationToken));
        Assert.Equal((-919, "08004"), (refused.SqlCode, refused.SqlState));
        Assert.Contains("TLS", refused.Message, StringComparison.Ordinal);
    }
}
