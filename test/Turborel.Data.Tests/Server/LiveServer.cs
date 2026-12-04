// The live tests' server (RULES.md R-TEST-8): a turboreld the environment
// variable TURBOREL_TEST_TURBORELD names, its path or a command line that
// runs one, as CI's `docker run ... ghcr.io/turborel/turborel:nightly`,
// serving a database of the tests' own directory, whose log tells commit
// positions, on the driver's own port, 17435, with its owner ANN, who signs
// in by password or certificate, SCRAM's
// verifiers of few iterations, TRUST_LOCAL, a Unix socket or named pipe,
// and TLS of the tests' own certificates, TLS 1.3 alone as the server's
// default, but where the platform's TLS has no TLS 1.3 it takes TLS 1.2
// too, so a run there works. Without the variable the live tests are
// skipped, so the unit tests stay deterministic (R-TEST-5). CI sets it on
// Linux, from the nightly image. A second turboreld, in memory, on a port
// the system picks, takes TCP over TLS alone, for the tests of its refusal
// of a client in the clear; it starts when a test first asks for it.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Transport;
using Xunit;

namespace Turborel.Data.Tests.Server;

/// <summary>The turboreld the live tests run against, one for the whole run.</summary>
public sealed class LiveServer : IAsyncLifetime
{
    /// <summary>The variable naming the turboreld to run.</summary>
    internal const string Variable = "TURBOREL_TEST_TURBORELD";

    /// <summary>The driver's own port for live servers.</summary>
    internal const int Port = 17435;

    /// <summary>The owner's name.</summary>
    internal const string Owner = "ANN";

    /// <summary>The owner's password.</summary>
    internal const string Password = "ann's password";

    /// <summary>How long the server may take to start.</summary>
    private static readonly TimeSpan StartWithin = TimeSpan.FromSeconds(60);

    private Process? _process;
    private string? _turboreld;
    private Task<(Process Process, int Port)>? _tlsOnly;

    /// <summary>Gets a value indicating whether a server runs for the live tests.</summary>
    internal bool Available => _process is not null;

    /// <summary>Gets the server's local socket, or on Windows its named pipe.</summary>
    internal string Socket { get; private set; } = string.Empty;

    /// <summary>Gets the tests' certificates.</summary>
    internal TestCertificates? Certificates { get; private set; }

    /// <summary>Gets the tests' own directory, under the system's temporary one.</summary>
    internal string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("turborel-cs-").FullName;

    /// <summary>Skips the calling test if no server runs.</summary>
    internal void Require() => Assert.SkipUnless(Available, $"{Variable} names no turboreld, so the live tests do not run");

    /// <inheritdoc/>
    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } turboreld)
        {
            return;
        }

        _turboreld = turboreld;
        Certificates = TestCertificates.Make(Directory);
        Socket = OperatingSystem.IsWindows() ? @"\\.\pipe\turborel-cs-test" : Path.Combine(Directory, "s");
        await AddOwnerAsync(turboreld).ConfigureAwait(false);
        _process = Process.Start(StartInfo(turboreld, [], Served())) ?? throw new InvalidOperationException("turboreld did not start");
        if (await ListenedAsync(_process, Password).ConfigureAwait(false) is null)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException("turboreld did not listen within its time");
        }

        await MakeOwnersSchemaAsync().ConfigureAwait(false);
    }

    /// <summary>The port of the second server, which takes TCP over TLS alone, started at the first call.</summary>
    /// <returns>Its port.</returns>
    internal async Task<int> TlsOnlyPortAsync()
    {
        Require();
        _tlsOnly ??= StartTlsOnlyAsync();
        return (await _tlsOnly.ConfigureAwait(false)).Port;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(_process).ConfigureAwait(false);
        _process = null;
        // One that failed to start was stopped as it failed.
        if (_tlsOnly is { } tlsOnly)
        {
            _tlsOnly = null;
            await ((Task)tlsOnly).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (tlsOnly.IsCompletedSuccessfully)
            {
                await StopAsync((await tlsOnly.ConfigureAwait(false)).Process).ConfigureAwait(false);
            }
        }

        System.IO.Directory.Delete(Directory, recursive: true);
    }

    private static async Task StopAsync(Process? process)
    {
        if (process is null)
        {
            return;
        }

        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }

        await process.WaitForExitAsync().ConfigureAwait(false);
        process.Dispose();
    }

    // Gives turboreld input on its standard input, then waits for the line
    // of its standard error that says where it listens: the line, or null
    // if none comes within its time. What it writes after is read and
    // dropped, so no pipe fills and stops it.
    private static async Task<string?> ListenedAsync(Process process, string input)
    {
        await process.StandardInput.WriteLineAsync(input).ConfigureAwait(false);
        process.StandardInput.Close();
        Task<string?> listening = ListeningAsync(process);
        if (await Task.WhenAny(listening, Task.Delay(StartWithin)).ConfigureAwait(false) != listening || await listening is not { } line)
        {
            return null;
        }

        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        return line;
    }

    // The second server: in memory, TLS required, on a port the system
    // picks, which it tells as it listens.
    private async Task<(Process Process, int Port)> StartTlsOnlyAsync()
    {
        string socket = OperatingSystem.IsWindows() ? @"\\.\pipe\turborel-cs-test-tls" : Path.Combine(Directory, "t");
        string[] start =
        [
            "--memory", "--set", "SERVER.PORT=0", "--set", $"SERVER.SOCKET={socket}", "--set", "SERVER.TLS=REQUIRED",
            "--set", $"SERVER.TLS_CERTIFICATE={Certificates!.ServerFile}", "--set", $"SERVER.TLS_KEY={Certificates.ServerKeyFile}",
        ];
        Process process = Process.Start(StartInfo(_turboreld!, [], start)) ?? throw new InvalidOperationException("turboreld did not start");
        // It says `listening at 127.0.0.1:<port>, <socket>`.
        if (await ListenedAsync(process, string.Empty).ConfigureAwait(false) is { } line
            && System.Text.RegularExpressions.Regex.Match(line, @"listening at [^ ,]+:(\d+)") is { Success: true } listening)
        {
            return (process, int.Parse(listening.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        await StopAsync(process).ConfigureAwait(false);
        throw new InvalidOperationException("the TLS-only turboreld did not listen within its time");
    }

    // The owner, made as the database is, before it is served.
    private async Task AddOwnerAsync(string turboreld)
    {
        using Process adding = Process.Start(StartInfo(turboreld, ["user", "add", Owner, "--owner"], Served()))
            ?? throw new InvalidOperationException("turboreld did not start");
        await adding.StandardInput.WriteLineAsync(Password).ConfigureAwait(false);
        adding.StandardInput.Close();
        Task<string> output = adding.StandardOutput.ReadToEndAsync();
        string errors = await adding.StandardError.ReadToEndAsync().ConfigureAwait(false);
        await adding.WaitForExitAsync().ConfigureAwait(false);
        _ = adding.ExitCode == 0 ? await output.ConfigureAwait(false) : throw new InvalidOperationException("turboreld did not add the owner: " + errors);
    }

    // The owner's schema, which a new database starts without.
    private static async Task MakeOwnersSchemaAsync()
    {
        NativeConnection owner = await NativeConnection.ConnectAsync(new TcpTarget("127.0.0.1", Port), Owner, new TrustMechanism()).ConfigureAwait(false);
        string[] statements =
        [
            $"CREATE SCHEMA AUTHORIZATION {Owner}",
            $"ALTER USER {Owner} SIGN IN BY PASSWORD OR CERTIFICATE",
            // Set here, not by --set, which reads 1.2 as a number where the
            // setting takes the choice '1.2'.
            .. (Data.Tls.TlsHandshake.HasTls13 ? [] : new[] { "SET DATABASE SERVER.TLS_LEAST_VERSION = '1.2'" }),
        ];
        foreach (string sql in statements)
        {
            await owner.SendAsync(new Request.Query(sql, Ends: true, []), default).ConfigureAwait(false);
            _ = await owner.ReceiveAsync(default).ConfigureAwait(false) as Reply.Complete ?? throw new InvalidOperationException($"the server refused {sql}");
        }

        await owner.TerminateAsync().ConfigureAwait(false);
    }

    private static async Task<string?> ListeningAsync(Process process)
    {
        while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.Contains("listening at", StringComparison.Ordinal))
            {
                return line;
            }
        }

        return null;
    }

    // The database and settings of the server the tests run against.
    private string[] Served()
    {
        string[] settings =
        [
            $"SERVER.PORT={Port}", "SERVER.TRUST_LOCAL=ON", $"SERVER.SOCKET={Socket}", "SERVER.PASSWORD_ITERATIONS=10000",
            "SERVER.LOGIN_DELAY_MS=0", "SERVER.TLS=ON", $"SERVER.TLS_CERTIFICATE={Certificates!.ServerFile}",
            $"SERVER.TLS_KEY={Certificates.ServerKeyFile}", $"SERVER.TLS_CLIENT_CA={Certificates.AuthorityFile}",
        ];
        return ["--dir", Path.Combine(Directory, "db"), "--log", Path.Combine(Directory, "log"), .. settings.SelectMany(s => new[] { "--set", s })];
    }

    // turboreld's command line, its database and settings first, then the
    // command, none to serve it.
    private static ProcessStartInfo StartInfo(string turboreld, string[] command, string[] served)
    {
        // A command line's words are split at spaces: the program, then its first arguments.
        string[] words = turboreld.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var start = new ProcessStartInfo(words[0])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in words[1..].Concat(served))
        {
            start.ArgumentList.Add(argument);
        }

        foreach (string argument in command)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}
