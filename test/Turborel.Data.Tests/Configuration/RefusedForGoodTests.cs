// A connection refused for good, SQLSTATE 08T01, against servers of the
// test's own on loopback. The server's failure is given as it sent it,
// never tried again, and no other server is tried after it, whether the
// Error comes before the server reads Hello or in reply to it [CLIENT
// Several servers] [CLIENT Pools].

using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Turborel.Data.Configuration;
using Turborel.Data.Pooling;
using Turborel.Data.Protocol;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Configuration;

/// <summary>Tests of a refusal for good, against several servers and through a pool.</summary>
public sealed class RefusedForGoodTests
{
    private const string Held = "the database is held: the account is suspended, call support";

    /// <summary>
    /// A server's refusal for good, sent before it reads Hello or in reply to
    /// it, is the failure given, its message exactly the server's; the server
    /// is connected to once, and the next server named is not tried.
    /// </summary>
    /// <param name="afterHello">Whether the server reads Hello before it refuses.</param>
    /// <returns>The task.</returns>
    [Theory]
    [Verifies("[CLIENT Several servers]")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusalForGoodIsNeitherRetriedNorFailedOver(bool afterHello)
    {
        await using FakeServer held = Refusing(afterHello);
        using var next = new TcpListener(IPAddress.Loopback, 0);
        next.Start();

        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => Settings(held, next).ConnectAsync(TestContext.Current.CancellationToken));

        RefusedAsSent(refused);
        await held.PlayedAsync();
        Assert.False(held.Waiting, "the refusing server was connected to once");
        Assert.False(next.Pending(), "the next server was not tried");
    }

    /// <summary>A pool's get, its connection refused for good, fails with the server's failure after one attempt, no connection left made.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Pools]")]
    public async Task APoolsGetIsRefusedAfterOneAttempt()
    {
        await using FakeServer held = Refusing(afterHello: false);
        using var next = new TcpListener(IPAddress.Loopback, 0);
        next.Start();
        ConnectionSettings settings = Settings(held, next);
        await using var pool = new ConnectionPool(settings.ConnectAsync);

        RefusedAsSent(await Assert.ThrowsAsync<TurborelException>(() => pool.GetAsync(TestContext.Current.CancellationToken)));
        await held.PlayedAsync();
        Assert.False(held.Waiting, "the refusing server was connected to once");
        Assert.False(next.Pending(), "the next server was not tried");
        Assert.Equal((0, 0), pool.Counts);
    }

    // A server that takes one connection, reads its Hello first if asked,
    // sends the refusal, then reads until the client closes.
    private static FakeServer Refusing(bool afterHello) => FakeServer.Start(async peer =>
    {
        if (afterHello)
        {
            _ = await peer.ExpectAsync(RequestKinds.Hello);
        }

        await peer.WriteAsync('E', Wire.Written(new Failure { SqlCode = -919, SqlState = "08T01", Message = Held }.Write));
        byte[] rest = new byte[64];
        try
        {
            int got;
            do
            {
                got = await peer.Stream.ReadAsync(rest, TestContext.Current.CancellationToken);
            }
            while (got > 0);
        }
        catch (IOException)
        {
            // The client went, as it was meant to.
        }
    });

    private static ConnectionSettings Settings(FakeServer held, TcpListener next)
    {
        int port = ((IPEndPoint)next.LocalEndpoint).Port;
        ConnectionOptions options = new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, $"127.0.0.1:{held.Port},127.0.0.1:{port}")
            .Set(ConnectionOptions.TlsMode, "disable").Set(ConnectionOptions.Passfile, "/nonexistent");
        return ConnectionSettings.ResolveIn(options, _ => null);
    }

    private static void RefusedAsSent(TurborelException refused) =>
        Assert.Equal(("08T01", -919, Held), (refused.SqlState, refused.SqlCode, refused.Message));
}
