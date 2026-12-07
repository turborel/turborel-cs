// Connecting as settings say, to one of several servers [CLIENT Several
// servers] [CLIENT TLS by mode], as turborel-client's failover does: each
// host tried in the order given, or in an order chosen at random for each
// connection, and each address a host's name resolves to in turn, every
// step within the connect timeout. A server reached, logged in to and of
// the role asked is kept; another is left and the next tried. A round
// that kept none, a host refusing as its database is opened again, or as a
// replica's database made anew awaits its group's state, SQLSTATE 08T02,
// is made again within the connect timeout, as
// turborel-client's failover/again.rs makes it (RULES.md D29). No server
// kept, the failure says why each was not.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tls;
using Turborel.Data.Transport;

namespace Turborel.Data.Configuration;

/// <summary>Connects as settings say.</summary>
internal static class Failover
{
    /// <summary>The multiplier of the generator that orders hosts at random (Knuth's MMIX linear congruential generator).</summary>
    private const ulong Multiplier = 6_364_136_223_846_793_005;

    /// <summary>Its increment (MMIX's).</summary>
    private const ulong Increment = 1_442_695_040_888_963_407;

    /// <summary>The high bits of its state taken for each draw, the low bits of such a generator being the weakest.</summary>
    private const int DrawShift = 33;

    /// <summary>Connects as <paramref name="settings"/> say.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="cancellationToken">Cancels the connecting.</param>
    /// <returns>The connection.</returns>
    internal static async Task<NativeConnection> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken)
    {
        // A local socket uses no TLS, so settings of local hosts alone trust
        // no authority, whatever the mode.
        NativeConnection.RefuseUnbounded(OfferOf(settings));
        TlsOptions? tls = settings.Hosts.Any(h => h is TcpHost) || settings.Range is not null ? TlsOf(settings) : null;
        long began = Stopwatch.GetTimestamp();
        TimeSpan wait = TimeSpan.Zero;
        var unread = new HashSet<ServerHost>();
        while (true)
        {
            long round = Stopwatch.GetTimestamp();
            (NativeConnection? connection, List<(string At, TurborelException Failure)> tried) = await RoundAsync(settings, tls, unread, cancellationToken).ConfigureAwait(false);
            if (connection is not null)
            {
                return connection;
            }

            wait = Pause(wait, Stopwatch.GetElapsedTime(round));
            if (!Again(tried, Stopwatch.GetElapsedTime(began), wait, settings.ConnectTimeout))
            {
                throw NoneKept(tried);
            }

            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Whether <paramref name="failure"/> refuses a login while the database is opened again in place, or while a replica's database made anew awaits its group's state, SQLSTATE 08T02, to be made again once it is open.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns>Whether it does.</returns>
    internal static bool Reopening(TurborelException failure) => failure.SqlState == TurborelException.Reopening;

    /// <summary>The least wait between rounds, so a round measured as no time never makes the rounds spin.</summary>
    internal static readonly TimeSpan LeastPause = TimeSpan.FromMilliseconds(1);

    /// <summary>The wait before the next round, after one that took <paramref name="round"/> and the wait <paramref name="before"/>: twice that one, or the round's time if that is longer, and at least <see cref="LeastPause"/>.</summary>
    /// <param name="before">The wait before.</param>
    /// <param name="round">How long the round took.</param>
    /// <returns>The wait.</returns>
    internal static TimeSpan Pause(TimeSpan before, TimeSpan round) =>
        TimeSpan.FromTicks(Math.Max(Math.Max(before.Ticks > long.MaxValue / 2 ? long.MaxValue : before.Ticks * 2, round.Ticks), LeastPause.Ticks));

    /// <summary>
    /// Whether the round that <paramref name="tried"/> is made again after
    /// waiting <paramref name="pause"/>: a host refused for a reopen, and the
    /// wait ends within <paramref name="limit"/> of the first round's start,
    /// <paramref name="spent"/> ago. With no limit, no round is made again.
    /// </summary>
    /// <param name="tried">Each address tried, and why it was not kept.</param>
    /// <param name="spent">The time since the first round began.</param>
    /// <param name="pause">The wait before the next round.</param>
    /// <param name="limit">The connect timeout, null for none.</param>
    /// <returns>Whether it is.</returns>
    internal static bool Again(IReadOnlyList<(string At, TurborelException Failure)> tried, TimeSpan spent, TimeSpan pause, TimeSpan? limit) =>
        limit is { } bound && spent + pause < bound && tried.Any(t => Reopening(t.Failure));

    // One round of the hosts, in the order the settings say: a connection
    // kept, or each failure in turn; a refusal not to be retried thrown.
    private static async Task<(NativeConnection? Connection, List<(string At, TurborelException Failure)> Tried)> RoundAsync(
        ConnectionSettings settings,
        TlsOptions? tls,
        HashSet<ServerHost> unread,
        CancellationToken cancellationToken)
    {
        ServerHost[] hosts = [.. settings.Hosts];
        if (settings.LoadBalance == LoadBalance.Random)
        {
            Shuffle(hosts, Seed());
        }

        var tried = new List<(string At, TurborelException Failure)>();
        foreach (ServerHost host in hosts)
        {
            if (settings.Gone.Contains(host))
            {
                tried.Add((host.ToString(), new TurborelException(-917, TurborelException.Fenced, "[DESIGN] the server is taken as gone: it answered TBS01 or TBR04, its database serving nothing until it is stopped")));
                continue;
            }

            // A host that refused with 08T04, not to be retried, is made
            // again in no later round (Turborel's RULES.md D3619).
            if (unread.Contains(host))
            {
                continue;
            }

            foreach ((string at, Target? target, TurborelException? unresolved) in await TargetsAsync(host, settings.Tls.ServerName, tls, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    return (target is null ? throw unresolved! : await AttemptOrFollowAsync(settings, host, target, tls, cancellationToken).ConfigureAwait(false), tried);
                }
                catch (TurborelException failure) when (failure.SqlState != TurborelException.NotRetried)
                {
                    if (TurborelException.SaysGone(failure.SqlState))
                    {
                        settings.Gone.Add(host);
                    }

                    if (failure.SqlState == TurborelException.RangeUnread)
                    {
                        _ = unread.Add(host);
                    }

                    tried.Add((at, failure));
                }
            }
        }

        return (null, tried);
    }

    /// <summary>Orders <paramref name="items"/> as drawn from <paramref name="seed"/> (Fisher and Yates, as Durstenfeld gives it): each order as likely, for a seed drawn at random.</summary>
    /// <typeparam name="T">What is ordered.</typeparam>
    /// <param name="items">The items.</param>
    /// <param name="seed">The seed.</param>
    internal static void Shuffle<T>(T[] items, ulong seed)
    {
        ulong state = seed;
        for (int i = items.Length - 1; i > 0; i--)
        {
            state = unchecked((state * Multiplier) + Increment);
            ulong drawn = (state >> DrawShift) % ((ulong)i + 1);
            (items[i], items[(int)drawn]) = (items[(int)drawn], items[i]);
        }
    }

    /// <summary>Gives the failure of a connection none of <paramref name="tried"/> gave.</summary>
    /// <param name="tried">Each address tried, and why it was not kept.</param>
    /// <returns>The failure.</returns>
    internal static TurborelException NoneKept(List<(string At, TurborelException Failure)> tried)
    {
        if (tried.Count == 1)
        {
            return tried[0].Failure;
        }

        bool refused = tried.Count > 0 && tried[^1].Failure.SqlState.StartsWith("28", StringComparison.Ordinal);
        string message = tried.Count == 0
            ? "[DESIGN] no server is named"
            : $"[DESIGN] no server was kept: {string.Join("; ", tried.Select(t => $"{t.At}: {t.Failure.Message}"))}";
        return new TurborelException(-919, refused ? "28000" : "08001", message);
    }

    // A seed of the system's randomness.
    private static ulong Seed() => BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(sizeof(ulong)));

    // How TLS is used, as the settings' mode says; null of disable. The
    // files are checked as the TLS is made, before any connection.
    private static TlsOptions? TlsOf(ConnectionSettings settings)
    {
        TlsFiles files = settings.Tls;
        if (settings.TlsMode == TlsMode.Disable)
        {
            return null;
        }

        // As turborel-client's TLS: the authorities read only where they are
        // checked, verify-ca and verify-full.
        bool verifies = SettingWords.Verifies(settings.TlsMode);
        if (verifies && files.Roots is { } roots)
        {
            _ = Pem.Certificates(roots);
        }

        if (verifies && files.Roots is null && !files.SystemRoots)
        {
            throw Protocol.ConnectionFailure.Of($"[DESIGN] no certificate authority is trusted, and tls_mode {SettingWords.Of(settings.TlsMode)} verifies the server's certificate: name the PEM file of the authority that signed it by tls_roots (the turborel command's --tls FILE), or trust the platform's by tls_system_roots (--tls-system-roots), or choose a weaker tls_mode knowingly (--tls-mode), as require, which encrypts without verifying, or disable, which is plain TCP");
        }

        if (settings.TlsCredentials is null && files.Certificate is not null && files.Key is null)
        {
            throw Protocol.ConnectionFailure.Of("[DESIGN] a client certificate is presented with its key, and none is named");
        }

        var options = new TlsOptions
        {
            RootsFile = files.Roots,
            SystemRoots = files.SystemRoots,
            CertificateFile = files.Certificate,
            KeyFile = files.Key,
            VerifyAuthority = verifies,
            VerifyName = settings.TlsMode == TlsMode.VerifyFull,
            Credentials = settings.TlsCredentials,
            LeastVersion = settings.TlsLeastVersion,
            KeyExchange = settings.TlsKeyExchange,
        };

        // The certificate presented is read before any connection, so one
        // that cannot be read fails it, under prefer too, not the TLS alone.
        _ = ClientCertificate.Of(options);
        return options;
    }

    // The targets of a host, each named: its local socket, or each address
    // its name resolves to, over TLS as tls says, the server's certificate
    // of server_name, else the host's.
    private static async Task<List<(string At, Target? Target, TurborelException? Unresolved)>> TargetsAsync(
        ServerHost host,
        string? serverName,
        TlsOptions? tls,
        CancellationToken cancellationToken)
    {
        if (host is LocalHost local)
        {
            return [(local.Path, new LocalTarget(local.Path), null)];
        }

        var tcp = (TcpHost)host;
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(tcp.Name, out IPAddress? literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(tcp.Name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            // This host's failure alone: the next is tried, as turborel-client's failover tries it.
            return [($"{tcp.Name}:{tcp.Port}", null, IoFailure.Of("resolve the name", e, timedOut: false))];
        }
        catch (OperationCanceledException e)
        {
            throw IoFailure.Of("resolve the name", new OperationCanceledException("the program cancelled the wait", e), timedOut: false);
        }

        TlsOptions? named = tls is null ? null : tls with { ServerName = serverName ?? tcp.Name };
        return [.. addresses.Select(a => ($"{tcp.Name} ({new IPEndPoint(a, tcp.Port)})", named is null ? (Target)new TcpTarget(a.ToString(), tcp.Port) : new TlsTarget(a.ToString(), tcp.Port, named), (TurborelException?)null))];
    }

    /// <summary>The most times one host's connection is sent on to another node, as a node sends a client to the writer of its range.</summary>
    private const int Sends = 3;

    // A connection to host over target, or, refused with 08T03 naming the
    // node that writes the range, to that node, at once, with the same
    // settings and TLS verifying it for the host its address names, as far
    // as three times in a row; else the refusal (Turborel's RULES.md D3610).
    private static async Task<NativeConnection> AttemptOrFollowAsync(ConnectionSettings settings, ServerHost host, Target target, TlsOptions? tls, CancellationToken cancellationToken)
    {
        try
        {
            return await AttemptAsync(settings, host, target, cancellationToken).ConfigureAwait(false);
        }
        catch (TurborelException first) when (first.SqlState == TurborelException.RangeElsewhere)
        {
            TurborelException failure = first;
            for (int sent = 0; sent < Sends; sent++)
            {
                if (SentOn(failure) is not { } writer)
                {
                    throw failure;
                }

                foreach ((_, Target? next, TurborelException? unresolved) in await TargetsAsync(writer, settings.Tls.ServerName, tls, cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        return next is null ? throw unresolved! : await AttemptAsync(settings, writer, next, cancellationToken).ConfigureAwait(false);
                    }
                    catch (TurborelException refused)
                    {
                        failure = refused;
                    }
                }
            }

            throw failure;
        }
    }

    /// <summary>The node a refusal of SQLSTATE 08T03 sends the connection on to: its detail's host and port, an IPv6 address in brackets; none of another refusal, of no detail, of no port or of an empty host.</summary>
    /// <param name="failure">The refusal.</param>
    /// <returns>The node, or null.</returns>
    internal static TcpHost? SentOn(TurborelException failure)
    {
        if (failure.SqlState != TurborelException.RangeElsewhere || failure.Detail is not { Length: > 0 } address)
        {
            return null;
        }

        int colon = address.LastIndexOf(':');
        if (colon < 0 || !ushort.TryParse(address.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out ushort port))
        {
            return null;
        }

        string name = address[..colon];
        if (name.StartsWith('[') && name.EndsWith(']'))
        {
            name = name[1..^1];
        }

        return name.Length == 0 ? null : new TcpHost(name, port);
    }

    // A connection to host over target, logged in and of the role asked;
    // under prefer, over plain TCP if TLS cannot be begun.
    private static async Task<NativeConnection> AttemptAsync(ConnectionSettings settings, ServerHost host, Target target, CancellationToken cancellationToken)
    {
        TimeSpan? within = settings.ConnectTimeout;
        (Target reached, (Stream Stream, TlsChannel? Channel) opened) = settings.TlsMode == TlsMode.Prefer && target is TlsTarget secured
            ? await PreferringAsync(secured, within, cancellationToken).ConfigureAwait(false)
            : (target, await target.OpenAsync(within, cancellationToken).ConfigureAwait(false));
        NativeConnection connection;
        try
        {
            Mechanism mechanism = Proof(settings, host, reached);
            if (reached.IsPlainTcp)
            {
                NativeConnection.RefuseInTheClear(mechanism);
            }

            var options = new ConnectOptions { Offer = OfferOf(settings), Timeouts = new Timeouts(within, null) };
            connection = await NativeConnection.LogInOverAsync(reached, opened, (settings.User, mechanism), options, cancellationToken).ConfigureAwait(false);
        }
        catch (TurborelException)
        {
            await opened.Stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        // A server that answers TBS01 later is taken as gone by the settings.
        connection.Gone = () => settings.Gone.Add(host);
        await ServerRole.CheckAsync(connection, settings.Target, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    // The stream to a TLS target, or, its handshake failing, to the same
    // address over plain TCP; a server that cannot be reached is not tried twice.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "R-LINT-3: the socket passes to the stream, which owns and disposes it.")]
    private static async Task<(Target Target, (Stream Stream, TlsChannel? Channel) Opened)> PreferringAsync(
        TlsTarget target,
        TimeSpan? within,
        CancellationToken cancellationToken)
    {
        Socket socket = await TcpTarget.ConnectAsync(target.Host, target.Port, within, cancellationToken).ConfigureAwait(false);
        try
        {
            (Stream stream, TlsChannel channel) = await TlsHandshake.SecureAsync(new NetworkStream(socket, ownsSocket: true), target.Host, target.Options, within, cancellationToken).ConfigureAwait(false);
            return (target, (stream, channel));
        }
        catch (TurborelException)
        {
            var plain = new TcpTarget(target.Host, target.Port);
            return (plain, await plain.OpenAsync(within, cancellationToken).ConfigureAwait(false));
        }
    }

    // What proves the user at host over target: SCRAM of a password, else
    // the certificate named, else trust, its channel bound as BindingFor
    // says; a binding required refused where none can be.
    private static Mechanism Proof(ConnectionSettings settings, ServerHost host, Target target)
    {
        Mechanism proof = settings.PasswordFor(host) is { } password
            ? new ScramMechanism(password) { Binding = settings.BindingFor(binds: true, target is TlsTarget), Cache = settings.KeyCache }
            : settings.Tls.Certificate is not null || settings.TlsCredentials is not null ? new CertificateMechanism() : new TrustMechanism();
        if (settings.BindingFor(proof is ScramMechanism, target is TlsTarget) == ChannelBinding.Require && !(proof is ScramMechanism && target is TlsTarget))
        {
            throw new TurborelException(-919, "28000", "[DESIGN] channel binding is required: SCRAM over TLS alone binds one");
        }

        return proof;
    }

    // What a connection of the settings asks for: every capability but
    // compression, and the program's name, if given, as the attribute application.
    private static Offer OfferOf(ConnectionSettings settings)
    {
        Offer offer = settings.ApplicationName is { } name ? Offer.Default.WithAttribute(Offer.Application, name) : Offer.Default;

        // A range named is Hello's attribute range, in place of any of that
        // name, so a node that does not write it sends the connection on
        // (Turborel's RULES.md D3610).
        if (settings.Range is ulong range)
        {
            offer = offer with { Attributes = [.. offer.Attributes.Where(a => a.Key != Capabilities.Range)] };
            offer = offer.WithAttribute(Capabilities.Range, range.ToString(CultureInfo.InvariantCulture));
        }

        return offer with
        {
            Database = settings.Database,
            Role = settings.Role,
        };
    }
}
