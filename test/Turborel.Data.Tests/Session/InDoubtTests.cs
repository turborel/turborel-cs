// A commit in doubt [PROTOCOL Errors and notices]: a COMMIT answered by
// SQLSTATE 08007, SQLCODE -922, whose outcome is unknown, is given whole
// to the program, the connection lost by it; the driver sends no second
// COMMIT and replays nothing, and IsTransient is false, so no retry policy
// replays it.

using System;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of a commit in doubt.</summary>
public sealed class InDoubtTests
{
    /// <summary>A COMMIT answered by 08007 fails with it whole, not transient, and nothing more is sent: no second COMMIT, no Terminate.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Errors and notices]")]
    [Verifies("[PROTOCOL Error 'E']")]
    public async Task ACommitInDoubtIsGivenAndNeverSentAgain()
    {
        byte[]? after = null;
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('K', Replies.Complete(active: true));
            Assert.Equal(Wire.Encode(new Request.Query("COMMIT", Ends: false, []))[5..], await peer.ExpectAsync(RequestKinds.Query));
            await peer.WriteAsync('E', Replies.Error(-922, "08007"));
            // Its side shut down, it reads what the client still sends until
            // the client closes: nothing, if no COMMIT is sent again.
            ((NetworkStream)peer.Stream).Socket.Shutdown(SocketShutdown.Send);
            using var rest = new MemoryStream();
            await peer.Stream.CopyToAsync(rest);
            after = rest.ToArray();
        });
        NativeConnection c = await NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", server.Port), "ann", new TrustMechanism(), new ConnectOptions { Timeouts = new Timeouts(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)) }, TestContext.Current.CancellationToken);
        _ = await c.QueryAsync("INSERT INTO T VALUES (1)", TestContext.Current.CancellationToken);

        TurborelException doubt = await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("COMMIT", TestContext.Current.CancellationToken));
        Assert.Equal((-922, "08007", false, true), (doubt.SqlCode, doubt.SqlState, doubt.IsTransient, c.IsLost));
        TurborelException again = await Assert.ThrowsAsync<TurborelException>(() => c.QueryAsync("COMMIT", TestContext.Current.CancellationToken));
        Assert.Equal("08007", again.SqlState);
        await c.DisposeAsync();
        await server.PlayedAsync();
        Assert.Empty(after!);
    }
}
