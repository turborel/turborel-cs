// A server taken as gone (RULES.md D32) [CLIENT Several servers]: one that
// answers TBS01 or TBR04, at login or to a statement, is passed for the
// next host, and every later connection the same settings, or a data
// source's pool, make passes it too, never sending to it again on its own.

using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Turborel.Data.Configuration;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Configuration;

/// <summary>Tests of hosts taken as gone.</summary>
public sealed class GoneHostTests
{
    /// <summary>How long a server waits for a connection that must not come.</summary>
    private static readonly TimeSpan Unasked = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// A server that answers a statement TBS01 is taken as gone: the next
    /// connection the settings make goes to the next host, the first server
    /// connected to no more.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D32")]
    public async Task AStatementAnsweredTbs01PassesItsHost()
    {
        bool again = true;
        await using var first = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('E', Replies.Error(-917, "TBS01", active: true));
            again = await ComesAgainAsync(peer);
        });
        await using var second = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
        });
        ConnectionSettings settings = Settings(first, second);

        await using NativeConnection fenced = await settings.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.Equal("TBS01", (await Assert.ThrowsAsync<TurborelException>(() => fenced.QueryAsync("SELECT 1", TestContext.Current.CancellationToken))).SqlState);
        Assert.True(settings.Gone.Contains(settings.Hosts[0]));
        NativeConnection next = await settings.ConnectAsync(TestContext.Current.CancellationToken);
        await next.TerminateAsync(TestContext.Current.CancellationToken);
        await first.PlayedAsync();
        await second.PlayedAsync();
        Assert.False(again);
    }

    /// <summary>
    /// A server that refuses a login TBR04 is passed for the next host, and a
    /// data source's pool, making its next connection, passes it too; with
    /// every host gone, connecting fails, naming each as gone.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[CLIENT Pools]")]
    [Verifies("[DESIGN] D32")]
    public async Task ALoginRefusedTbr04PassesItsHostForThePool()
    {
        bool again = true;
        await using var removed = FakeServer.Start(async peer =>
        {
            _ = await peer.ExpectAsync(RequestKinds.Hello);
            await peer.WriteAsync('E', Replies.Error(-917, "TBR04"));
            again = await ComesAgainAsync(peer);
        });
        await using var member = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            for (int borrowed = 0; borrowed < 2; borrowed++)
            {
                _ = await peer.ExpectAsync(RequestKinds.Query);
                await peer.WriteAsync('E', Replies.Error(-917, "TBR04", active: false));
            }
        });
        await using var source = TurborelDataSource.Create(
            $"host=127.0.0.1:{removed.Port},127.0.0.1:{member.Port};user=ann;tls_mode=disable;passfile=/nonexistent;connect_timeout=5");

        await using (TurborelConnection connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await using TurborelCommand command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            Assert.Equal("TBR04", (await Assert.ThrowsAsync<TurborelException>(() => command.ExecuteScalarAsync(TestContext.Current.CancellationToken))).SqlState);
        }

        TurborelException none = await Assert.ThrowsAsync<TurborelException>(async () => await source.OpenConnectionAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, source.Settings.Gone.Count);
        Assert.Contains("taken as gone", none.Message, StringComparison.Ordinal);
        source.Settings.Gone.Clear();
        Assert.Equal(0, source.Settings.Gone.Count);
        await removed.PlayedAsync();
        Assert.False(again);
    }

    /// <summary>
    /// A backup's refusal of a change, SQLSTATE 25000 of SQLCODE -917, the
    /// SQLCODE TBS01 and TBR04 have, leaves its host usable: none is taken as
    /// gone, and the next connection goes to the first host again.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Several servers]")]
    [Verifies("[DESIGN] D32")]
    public async Task ABackupsRefusalKeepsItsHost()
    {
        await using var backup = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);
            await peer.WriteAsync('E', Replies.Error(-917, "25000", active: true));
            _ = await peer.ExpectAsync(RequestKinds.Terminate);
            await peer.EndAsync();
            (TcpClient client, FakeServer.Peer again) = await peer.AcceptAsync();
            using (client)
            {
                await again.LogInAsync();
                _ = await again.ExpectAsync(RequestKinds.Terminate);
                await again.EndAsync();
            }
        });
        await using var other = FakeServer.Start(_ => Task.CompletedTask);
        ConnectionSettings settings = Settings(backup, other);

        NativeConnection first = await settings.ConnectAsync(TestContext.Current.CancellationToken);
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => first.QueryAsync("INSERT INTO T VALUES (1)", TestContext.Current.CancellationToken));
        Assert.Equal((-917, "25000", false, 0), (refused.SqlCode, refused.SqlState, first.IsLost, settings.Gone.Count));
        await first.TerminateAsync(TestContext.Current.CancellationToken);
        NativeConnection second = await settings.ConnectAsync(TestContext.Current.CancellationToken);
        await second.TerminateAsync(TestContext.Current.CancellationToken);
        await backup.PlayedAsync();
    }

    // Whether a client connects to the server again within a while.
    private static async Task<bool> ComesAgainAsync(FakeServer.Peer peer)
    {
        Task<(TcpClient Client, FakeServer.Peer Peer)> accepted = peer.AcceptAsync();
        if (await Task.WhenAny(accepted, Task.Delay(Unasked)) != accepted)
        {
            return false;
        }

        (await accepted).Client.Dispose();
        return true;
    }

    private static ConnectionSettings Settings(FakeServer first, FakeServer second) =>
        ConnectionSettings.ResolveIn(
            new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, $"127.0.0.1:{first.Port},127.0.0.1:{second.Port}")
                .Set(ConnectionOptions.TlsMode, "disable").Set(ConnectionOptions.Passfile, "/nonexistent"),
            _ => null);
}
