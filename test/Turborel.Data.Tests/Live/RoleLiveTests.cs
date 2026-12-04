// A database and a role named as a connection signs in, against a real
// turboreld (RULES.md R-TEST-8) [PROTOCOL Hello 'H'] [PROTOCOL
// ChangeUser 'U'] [PROTOCOL Reset 'W']: a role granted set before the
// first statement, again after Reset, and by ChangeUser for the new user;
// one not granted refused, 0P000, the connection closed; a default role
// granted no more passed over, told by 01T03; a database not served
// refused, 08004.

using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Live;

/// <summary>Live tests of the database and role a connection names.</summary>
/// <param name="server">The live server.</param>
public sealed class RoleLiveTests(LiveServer server)
{
    /// <summary>
    /// A role granted is set as the session signs in, and again by Reset;
    /// ChangeUser to another user begins with that user's default role, or
    /// the role it names; a role not granted is refused, 0P000, the
    /// connection closed; a default role revoked is passed over, told by a
    /// Notice of 01T03 before Ready.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Hello 'H']")]
    [Verifies("[PROTOCOL ChangeUser 'U']")]
    [Verifies("[PROTOCOL Reset 'W']")]
    [Verifies("[PROTOCOL Opening a connection]")]
    [Verifies("[PROTOCOL Capabilities]")]
    public async Task ARoleIsSetAsTheSessionBegins()
    {
        server.Require();
        await using NativeConnection ann = await Live.ConnectAsync();
        string clerk = Live.Table("CLERK");
        string other = Live.Table("OTHER");
        string bob = Live.Table("BOB");
        ann.Autocommit = true;
        foreach (string sql in new[] { $"CREATE ROLE {clerk}", $"CREATE ROLE {other}", $"CREATE USER {bob} PASSWORD 'secret' DEFAULT ROLE {other}", $"GRANT {clerk} TO {bob}", $"GRANT {other} TO {bob}" })
        {
            _ = await ann.DoneAsync(sql);
        }

        await using NativeConnection asClerk = await AsAsync(bob, clerk);
        Assert.True(asClerk.Has(Capabilities.Role) && asClerk.Has(Capabilities.Database));
        Assert.Equal(clerk, await CurrentRoleAsync(asClerk));
        await asClerk.ResetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(clerk, await CurrentRoleAsync(asClerk));
        await ann.ChangeUserAsync(bob, new TrustMechanism(), TestContext.Current.CancellationToken);
        Assert.Equal(other, await CurrentRoleAsync(ann));
        await ann.ChangeUserAsync(LiveServer.Owner, new TrustMechanism(), TestContext.Current.CancellationToken);
        _ = await ann.DoneAsync($"REVOKE {other} FROM {bob} RESTRICT");
        await ann.ChangeUserAsync(bob, new TrustMechanism(), clerk, TestContext.Current.CancellationToken);
        Assert.Equal(clerk, await CurrentRoleAsync(ann));

        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => AsAsync(bob, other));
        Assert.Equal("0P000", refused.SqlState);
        await using NativeConnection passed = await AsAsync(bob, null);
        Assert.Contains(passed.TakeNotices(), n => n.SqlState == "01T03");
    }

    /// <summary>A database the server does not serve is refused as the connection opens, 08004, before the user is proved.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Hello 'H']")]
    [Verifies("[PROTOCOL Capabilities]")]
    public async Task ADatabaseNotServedIsRefused()
    {
        server.Require();
        TurborelException refused = await Assert.ThrowsAsync<TurborelException>(() => NativeConnection.ConnectAsync(
            new TcpTarget("127.0.0.1", LiveServer.Port), LiveServer.Owner, new TrustMechanism(), new ConnectOptions { Offer = Offer.Default with { Database = "NOWHERE" } }, TestContext.Current.CancellationToken));
        Assert.Equal(("08004", true), (refused.SqlState, refused.IsTransient));
    }

    private static Task<NativeConnection> AsAsync(string user, string? role) => NativeConnection.ConnectAsync(
        new TcpTarget("127.0.0.1", LiveServer.Port), user, new TrustMechanism(), new ConnectOptions { Offer = Offer.Default with { Role = role } }, TestContext.Current.CancellationToken);

    private static async Task<string?> CurrentRoleAsync(NativeConnection connection) =>
        Live.Texts(Assert.Single(await connection.RowsAsync("VALUES CURRENT_ROLE")))[0];
}
