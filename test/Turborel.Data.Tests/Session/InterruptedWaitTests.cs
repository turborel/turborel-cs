// A wait a signal interrupts (RULES.md D34) [CLIENT Timeouts]: the
// runtime makes an interrupted read again, so a signal is no failure of
// the connection, and each wait is bounded by one deadline set as it
// began, on a monotonic clock, so signals never make it wait the whole
// timeout again.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of waits a signal interrupts.</summary>
public sealed class InterruptedWaitTests
{
    /// <summary>The read timeout of the wait the signals interrupt.</summary>
    private static readonly TimeSpan Read = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A read the process's own signals interrupt, every 100 ms, ends as its
    /// read timeout runs out, a second after it began, with the timeout's
    /// failure: neither failed by a signal nor made to wait the timeout
    /// again.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Timeouts]")]
    [Verifies("[DESIGN] D34")]
    public async Task AnInterruptedReadEndsAtItsDeadline()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("signals are of Unix alone");
            return;
        }

        int delivered = 0;
        using var handler = PosixSignalRegistration.Create(PosixSignal.SIGWINCH, context =>
        {
            _ = Interlocked.Increment(ref delivered);
            context.Cancel = true;
        });
        await using var server = FakeServer.Start(async peer =>
        {
            await peer.LogInAsync();
            _ = await peer.ExpectAsync(RequestKinds.Query);

            // It never answers; the client closes.
            byte[] rest = new byte[64];
            while (await peer.Stream.ReadAsync(rest) > 0)
            {
            }
        });
        var options = new ConnectOptions { Timeouts = new Timeouts(TimeSpan.FromSeconds(5), Read) };
        await using NativeConnection c = await NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", server.Port), "ann", new TrustMechanism(), options, TestContext.Current.CancellationToken);

        long began = Stopwatch.GetTimestamp();
        Task<Outcome> waiting = c.QueryAsync("VALUES 1", TestContext.Current.CancellationToken);
        while (!waiting.IsCompleted)
        {
            using var signal = Process.Start("kill", ["-WINCH", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            await signal.WaitForExitAsync(TestContext.Current.CancellationToken);
            await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
        }

        TurborelException failed = await Assert.ThrowsAsync<TurborelException>(() => waiting);
        TimeSpan took = Stopwatch.GetElapsedTime(began);
        Assert.Equal("08006", failed.SqlState);
        Assert.Contains("did not answer in time", failed.Message, StringComparison.Ordinal);
        Assert.InRange(took, Read - TimeSpan.FromMilliseconds(50), Read * 2);
        Assert.True(Volatile.Read(ref delivered) >= 3, $"{delivered} signals delivered");
    }
}
