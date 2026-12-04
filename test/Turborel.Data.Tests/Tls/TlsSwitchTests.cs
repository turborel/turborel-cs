// macOS's .NET without Network.framework, which has no TLS 1.3: a
// connection of TLS 1.3 alone fails before its handshake, saying to turn
// it on or name 1.2 (RULES.md D26). The switch is the whole process's, so
// these tests run alone, no other test connecting while it is off.

using System;
using System.IO;
using System.Threading.Tasks;
using Turborel.Data.Tests.Support;
using Turborel.Data.Tls;
using Xunit;

namespace Turborel.Data.Tests.Tls;

/// <summary>The tests that change the process's Network.framework switch, or whose own TLS server it fails under load, run alone.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class TlsSwitches;

/// <summary>Tests of TLS on macOS with the Network.framework switch off.</summary>
[Collection(typeof(TlsSwitches))]
public sealed class TlsSwitchTests
{
    /// <summary>On macOS without Network.framework, TLS 1.3 alone fails before its handshake, saying to turn it on or name 1.2.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Versions and key exchange]")]
    [Verifies("[DESIGN] D26")]
    public async Task WithoutNetworkFrameworkTlsOneThreeFails()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "the switch is of macOS alone");
        AppContext.SetSwitch(TlsHandshake.NetworkFramework, false);
        try
        {
            using var stream = new MemoryStream();
            TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() =>
                TlsHandshake.SecureAsync(stream, "localhost", new TlsOptions(), null, TestContext.Current.CancellationToken));
            Assert.Contains("set tls_least_version to 1.2", failed.Message, StringComparison.Ordinal);
        }
        finally
        {
            AppContext.SetSwitch(TlsHandshake.NetworkFramework, true);
        }
    }
}
