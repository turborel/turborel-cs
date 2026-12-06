// Server statements released as the program lets go of them, against a
// real turboreld, which holds at most SERVER.MAX_STATEMENTS, 1024, on a
// connection (RULES.md R-TEST-8, D37) [CLIENT Prepared statements]: 3000
// commands on one connection, each prepared and run as a program's request
// does, disposed or let go undisposed, never refused with TB918.

using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Turborel.Data.Tests.Server;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Live;

/// <summary>Live tests of server statements released.</summary>
/// <param name="server">The live server.</param>
public sealed class StatementReleaseLiveTests(LiveServer server)
{
    /// <summary>The commands each test prepares on one connection, past the server's 1024.</summary>
    private const int Requests = 3000;

    /// <summary>3000 commands on one connection, each made, prepared, run and disposed as a request does, are never refused with TB918.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[DESIGN] D37")]
    public async Task DisposedCommandsReleaseTheirStatements()
    {
        server.Require();
        await using TurborelConnection connection = await OpenAsync();
        for (int request = 0; request < Requests; request++)
        {
            await using TurborelCommand command = connection.CreateCommand();
            command.CommandText = "VALUES CAST(? AS INTEGER)";
            _ = command.Parameters.AddWithValue("n", request);
            await command.PrepareAsync(TestContext.Current.CancellationToken);
            Assert.Equal(request, Convert.ToInt32(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), CultureInfo.InvariantCulture));
        }
    }

    /// <summary>3000 commands on one connection, each prepared and run, then let go undisposed and reclaimed by the garbage collector now and then, are never refused with TB918.</summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[CLIENT Prepared statements]")]
    [Verifies("[DESIGN] D37")]
    public async Task CommandsLetGoUndisposedReleaseTheirStatements()
    {
        server.Require();
        await using TurborelConnection connection = await OpenAsync();
        for (int request = 0; request < Requests; request++)
        {
            Assert.Equal(request, RunUndisposed(connection, request));
            if (request % 200 == 199)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }

    // One request's command, prepared and run, then let go undisposed.
    [MethodImpl(MethodImplOptions.NoInlining)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The command is let go undisposed on purpose, as a program may.")]
    private static int RunUndisposed(TurborelConnection connection, int request)
    {
        TurborelCommand command = connection.CreateCommand();
        command.CommandText = "VALUES CAST(? AS INTEGER)";
        _ = command.Parameters.AddWithValue("n", request);
        command.Prepare();
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static async Task<TurborelConnection> OpenAsync()
    {
        var connection = new TurborelConnection($"host=127.0.0.1:{LiveServer.Port};user=ann;tls_mode=disable;passfile=/nonexistent;pooling=false");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }
}
