// The range of a cluster a connection names, against a real turboreld,
// which is no node of a cluster (RULES.md R-TEST-8, D36) [PROTOCOL
// Capabilities] [CLIENT Where settings come from]: a connection that asks
// for `range` and names none is served; one that names range 1 is refused,
// 08004, before the user is proved.

using System.Threading.Tasks;
using Turborel.Data.Configuration;
using Turborel.Data.Session;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Live;

/// <summary>Live tests of the range a connection names.</summary>
/// <param name="server">The live server.</param>
public sealed class RangeLiveTests(LiveServer server)
{
    /// <summary>A plain server serves a connection that asks for <c>range</c> and names none, and refuses one that names range 1 with 08004.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Capabilities]")]
    [Verifies("[CLIENT Where settings come from]")]
    [Verifies("[DESIGN] D36")]
    public async Task APlainServerRefusesARangeNamed()
    {
        server.Require();
        await using NativeConnection plain = await Settings(null).ConnectAsync(TestContext.Current.CancellationToken);
        Assert.Equal(LiveServer.Owner, plain.Authorization);

        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => Settings("1").ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal("08004", refused.SqlState);
    }

    private static ConnectionSettings Settings(string? range)
    {
        ConnectionOptions options = new ConnectionOptions().Set(ConnectionOptions.User, "ann").Set(ConnectionOptions.Host, $"127.0.0.1:{LiveServer.Port}")
            .Set(ConnectionOptions.TlsMode, "disable").Set(ConnectionOptions.Passfile, "/nonexistent").Set(ConnectionOptions.ConnectTimeout, "5");
        return ConnectionSettings.ResolveIn(range is null ? options : options.Set(ConnectionOptions.Range, range), _ => null);
    }
}
