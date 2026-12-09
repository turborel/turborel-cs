# Connections

[Contents](README.md)

## NAME

`NativeConnection`, the low-level client's connection: its targets,
mechanisms, TLS, offer, timeouts, what it is told, the control of its
session, cancel and end. Its statements are on the page
[Statements and Cursors](22-statements.md).

## SYNOPSIS

```csharp
namespace Turborel.Data.Session;

public sealed partial class NativeConnection : IAsyncDisposable
{
    public static Task<NativeConnection> ConnectAsync(Target target, string user, Mechanism mechanism,
        ConnectOptions? options = null, CancellationToken cancellationToken = default);
    public static Task<NativeConnection> OpenAsync(Stream stream, string user, Mechanism mechanism,
        Offer? offer = null, CancellationToken cancellationToken = default);
    public static Task<NativeConnection> OpenWithinAsync(Stream stream, string user, Mechanism mechanism,
        ConnectOptions? options = null, CancellationToken cancellationToken = default);

    public string Authorization { get; }
    public string Server { get; }
    public Target? Target { get; }
    public IReadOnlyList<string> Granted { get; }
    public IReadOnlyDictionary<string, string> Settings { get; }
    public string? Setting(string name);
    public bool Has(string capability);
    public bool InTransaction { get; }
    public bool IsLost { get; }
    public uint MaxBody { get; set; }
    public TimeSpan? ReadTimeout { get; }
    public void SetReadTimeout(TimeSpan? within);
    public Canceller? Canceller { get; }
    public Task TerminateAsync(CancellationToken cancellationToken = default);
    public Task CloseAsync(CancellationToken cancellationToken = default);
    public ValueTask DisposeAsync();

    public Action<TurborelNotice>? NoticeHandler { get; set; }
    public IReadOnlyList<TurborelNotice> TakeNotices();
    public void SetQueryAttributes(IReadOnlyList<KeyValuePair<string, string>> attributes);
    public Task PingAsync(CancellationToken cancellationToken = default);
    public Task ResetAsync(CancellationToken cancellationToken = default);
    public Task ChangeUserAsync(string user, Mechanism mechanism, CancellationToken cancellationToken = default);
    public Task ChangeUserAsync(string user, Mechanism mechanism, string? role, CancellationToken cancellationToken = default);
}

public sealed record ConnectOptions { Offer Offer; Timeouts Timeouts; }
public sealed record Offer
{
    public static Offer Default { get; }
    public static Offer None();
    public Offer Compressed();
    public Offer WithAttribute(string name, string value);
    public string? Database { get; init; }
    public string? Role { get; init; }
    public IReadOnlyList<string> Capabilities { get; init; }
    public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; init; }
    public int CompressFrom { get; init; }
}
public sealed class Canceller
{
    public static readonly TimeSpan CancelWithin;
    public Task CancelAsync(TimeSpan? within = null, CancellationToken cancellationToken = default);
}
public static class StatusNames { Authorization, Schema, ReadOnly, ServerVersion, ServerReadOnly, Catalog, Owner }

namespace Turborel.Data.Transport;

public abstract class Target;
public sealed class TcpTarget(string host, int port = TcpTarget.DefaultPort) : Target;
public sealed class LocalTarget(string path) : Target;
public sealed record Timeouts(TimeSpan? Connect, TimeSpan? Read)
{
    public static readonly TimeSpan ConnectWithin, TerminateWithin;
    public static Timeouts Default { get; }
}

namespace Turborel.Data.Tls;

public sealed class TlsTarget(string host, int port, TlsOptions options) : Target;
public sealed record TlsOptions
{
    string? RootsFile; bool SystemRoots; string? CertificateFile; string? KeyFile;
    string? ServerName; bool VerifyAuthority = true; bool VerifyName = true;
    TlsVersion LeastVersion = TlsVersion.Tls13; IReadOnlyList<string> KeyExchange = KeyExchange.Default;
    TlsCredentials? Credentials;
}
public sealed class TlsCredentials
{
    public TlsCredentials(X509Certificate2 certificate, X509Certificate2Collection? chain = null);
    public static TlsCredentials FromPem(string chain, string key);
    public X509Certificate2 Certificate { get; }
    public X509Certificate2Collection Chain { get; }
    public void Replace(X509Certificate2 certificate, X509Certificate2Collection? chain = null);
}
public sealed record TlsChannel(ReadOnlyMemory<byte>? Certificate);

namespace Turborel.Data.Authentication;

public abstract class Mechanism;
public sealed class TrustMechanism : Mechanism;
public sealed class PasswordMechanism(string password) : Mechanism;
public sealed class CertificateMechanism : Mechanism;
public sealed class ScramMechanism(string password) : Mechanism
{
    public bool InTheClear { get; set; }
    public ChannelBinding Binding { get; set; }
    public KeyCache? Cache { get; set; }
}
public enum ChannelBinding { Prefer, Disable, Require }
public sealed class KeyCache
{
    public const int Entries = 64;
    public int Count { get; }
    public (long Hits, long Misses) Lookups { get; }
    public void Clear();
}
```

## DESCRIPTION

The low-level client is asynchronous alone: each method that waits on
the server returns a task and takes a `CancellationToken`. The standard
API gives each its synchronous form (RULES.md D15).

### Connecting

`ConnectAsync` reaches `target`, sends Hello as `user` with the
mechanism's first message, answers each Challenge by the mechanism, and
returns once the server sends Ready. A Status the server sends before
Ready is kept; Ready gives the session's authorization identifier,
`Authorization`, the server's product, `Server`, the capabilities
granted, `Granted`, in the order of the protocol's table, and the key a
cancel sends, which the connection never shows.

`OpenAsync` logs in over a stream the program opened, as a TLS stream
of its own. Such a connection has no `Target`, so no `Canceller`, and
its reads are bounded by the stream's maker: `SetReadTimeout` is refused.
`OpenWithinAsync` logs in over a stream the program opened as
`OpenAsync` does, and bounds it as its options' `Timeouts` say, as a
connection the driver makes: `SetReadTimeout` changes it, and
`TerminateAsync` waits as below. A mechanism bound to its TLS channel by
`Bind`, before the stream is given, carries SCRAM-SHA-256-PLUS over it.

| Target | Reaches |
|---|---|
| `TcpTarget` | TCP at `host`, port 7422 unless another is given |
| `TlsTarget` | TCP at `host`, then TLS begun on the same port |
| `LocalTarget` | the Unix socket at `path`; on Windows the named pipe of that name, as `\\.\pipe\turborel` |

### Mechanisms

| Mechanism | Name | Sends |
|---|---|---|
| `TrustMechanism` | `trust` | nothing: the server takes the user named, if its SERVER.TRUST_LOCAL lets it |
| `PasswordMechanism` | `password` | the password's UTF-8, whole |
| `CertificateMechanism` | `certificate` | nothing: the TLS client certificate's common name names the user |
| `ScramMechanism` | `scram-sha-256`, or `scram-sha-256-plus` when bound | SCRAM-SHA-256's exchange (RFC 5802, RFC 7677) |

A password and SCRAM are secret: over plain TCP the connection refuses
them before it connects, SQLSTATE 28000, unless `InTheClear` is set on
SCRAM, for a server whose SERVER.SCRAM_WITHOUT_TLS is ON. SCRAM checks
the server's signature before its last, empty Answer, and the connection
is refused, SQLSTATE 08006, if Ready comes before the server has proved
it knows the user's verifier.

Over TLS, SCRAM binds the exchange by `tls-server-end-point`, the hash
of the certificate the server presented, over TLS 1.2 and TLS 1.3 alike:
.NET's TLS gives no keying material to export, so `tls-exporter` is not
used (RULES.md D8). A certificate whose signature names no hash, or two,
defines no binding; SCRAM then says it could bind, and the server offered
none. `Binding` chooses: `Prefer` binds where it can, `Disable` never
binds, and `Require` refuses, SQLSTATE 28000, an exchange that is not
bound. A channel binds the login it is given to alone: a mechanism used
again binds afresh, so over a Unix socket after TLS it is SCRAM-SHA-256.

`Cache`, a `KeyCache`, keeps the keys a password derived after a login
the server proved, found again by the salt, the iterations and a tag of
the password under a random secret of the cache's own, so a later login
of the same salt and iterations skips the derivation. It holds at most
64 entries, the oldest dropped first, and drops an entry a refused login
used. It is held in the process's memory alone. `Lookups` counts its
hits and misses.

### TLS

`TlsOptions` names the authorities trusted: a PEM file, `RootsFile`; the
platform's, `SystemRoots`, the files SSL_CERT_FILE and SSL_CERT_DIR
name in place of the system's store when either variable is set; or
both. With neither, a connection that verifies the authority is
refused. The server's certificate must be issued by one of them, not by
itself, and of `ServerName`, or else of the host's name.
`VerifyAuthority` and `VerifyName` turn either check off.
`LeastVersion` is TLS 1.3 alone by default, as the server takes by
default, and `Tls12` takes TLS 1.2 too, for a server that has no TLS
1.3. .NET's TLS speaks TLS 1.3 on Linux and on Windows 11 and Windows
Server 2022 or later, and on macOS where the program turns on the
AppContext switch `System.Net.Security.UseNetworkFramework`, as in its
project's `<RuntimeHostConfigurationOption>`; without it macOS's speaks
TLS 1.2 at most, and a connection asking TLS 1.3 alone fails before its
handshake, SQLSTATE 08006, saying so. Under `tls_mode=prefer` a
connection whose TLS fails, there or anywhere, connects over plain TCP,
unencrypted; a mode that requires TLS never does. `KeyExchange` names the key exchange groups, of
`KeyExchange.Names`, checked before any connection, a list of none, of
an unknown name or of a group twice refused with 08001; .NET's TLS takes
no list of groups for a connection, so the platform's TLS offers its own
(RULES.md D26).
`CertificateFile` and `KeyFile` name the PEM files of a certificate
chain and its key, which the client presents. `Credentials` presents a
certificate and key held in memory instead, with no file written: a
`TlsCredentials` of an `X509Certificate2` holding its key, with its
chain, or of PEM text by `FromPem`. One with no key, a key not its own,
or one expired is refused before any connection, SQLSTATE 08001.
`Replace` puts another in place for each connection made after; those
made go on with the one they presented. No setting names credentials,
as each is text a program may show.

### What a connection asks for, and what it is told

`Offer.Default` asks for every capability but compression. `Offer.None()`
asks for none, and the connection then sees the protocol's first form,
byte for byte; `Compressed()` adds compression, which begins after Ready:
a frame of `CompressFrom` bytes or more, its header included, 1024 unless
set, goes compressed where it comes out shorter;
`WithAttribute` adds a connection attribute, such as `Offer.Application`,
which every server reads, granted or not. Attributes past the protocol's
bounds, more than 32, a name empty or longer than 64 bytes, or a value
longer than 1024, refuse the connection with SQLSTATE 08001 before any
connection is made (RULES.md D30). `Database` *(extension)* names
the database, of those the server serves, refused with 08004 before the
user is proved if it serves none of the name; `Role` *(extension)* the
role the session sets before its first statement, as SET ROLE of it
would, over the user's default role, refused with 0P000, the connection
closed, if it is granted neither to the user nor to PUBLIC. Each goes in
Hello whether or not `database` and `role` are granted, as every server
of this release reads them. A default role granted no more is passed
over and told by a Notice of 01T03 before Ready. `Has` tells whether a
capability was granted; a method that needs one not granted fails before
it sends anything.

`Settings` holds each session setting as the server last told it, at
login and after each statement that changed it; `Setting` reads one, or
null. `StatusNames` names those the server tells besides the settings a
session sets for itself. `InTransaction` tells whether a transaction is
open, as the server last said.

### Notices

A Notice the server sends, before the reply of the statement that raised
it, goes to `NoticeHandler` as it comes; with no handler the last 64 are
kept, the oldest dropped first, and `TakeNotices` takes them.

### Controlling the session

`PingAsync`, once `ping` is granted, asks whether the server answers,
with no worker of its taken; it may be sent at any point after Ready.
`ResetAsync`, once `reset` is granted, returns the session to its state
at login: its transaction rolled back, told by notice 01T01; its
prepared statements, cursors, a copy, temporary tables and settings
gone, each setting told again; its authentication and cancel key kept.
`ChangeUserAsync`, once `change-user` is granted, logs in again as
`user` by the steps of a login, and renews the session as `ResetAsync`
does, as that user's, under a new cancel key; no transaction is active
after it, and the last statement's warning is gone. The new session
begins with the new user's default role, or, once `role` is granted, the
role `role` names, which `ResetAsync` sets again after. A refusal ends
the connection; a SCRAM mechanism's keys are kept in its cache, as
turborel-client keeps them. `SetQueryAttributes`, once
`query-attributes` is granted, sets the attributes each later Query and
Execute carries, read in SQL by QUERY_ATTRIBUTE; none, for none. Query
attributes past the bounds are refused with SQLSTATE 08006 as the
statement is sent, nothing sent and the connection kept.

### Timeouts

`Timeouts.Connect`, 30 seconds by default, bounds connecting, TLS and
each step of the login; `Timeouts.Read`, none by default, bounds each
read and write after. `SetReadTimeout` changes a connection's. A named
pipe on Windows is bounded only as it is opened: `SetReadTimeout` keeps
its value, and `ReadTimeout` says it, but it bounds no read. A wait that runs out,
or a `CancellationToken` cancelled during one, loses the connection.
`MaxBody` bounds a reply's body, 16 MiB by default; a longer reply loses
the connection. One longer than .NET's longest array is refused as it is
set, SQLSTATE TB910.

A reply whose frame is whole but holds a value the client cannot take,
as damaged JSON or a truth value other than 0 or 1, fails its request
with that value's error, SQLCODE -916, or -900 of JSON past Turborel's
limits. The rest of the request's replies are read past first, so the
next request gets its own, and the connection goes on. A frame that is
itself malformed, cut short or with bytes after its last field, loses
the connection, SQLSTATE 08006 ([Appendix A: Types](../appendix/a-types.md)).

### Ending

`TerminateAsync` sends Terminate: the session ends, its transaction
committed or rolled back as SESSION.COMMIT_AT_END says, and the
connection closes. A Notice or a Status the server sends before closing
is read past; an Error it sends, as of a commit that fails then, is
given. It waits at most the read timeout for the server's close, or 60
seconds without one; over a stream given to `OpenAsync`, as the stream's
maker set it. `CloseAsync` commits nothing: it abandons a copy under way
and sends ROLLBACK if a transaction is open, whatever
SESSION.COMMIT_AT_END says, then terminates; a ROLLBACK that fails on a
working connection fails it, nothing ended (RULES.md D25).
`DisposeAsync` closes a connection not lost so, any failure ignored,
then closes its stream; a pool discards a connection so too. A
connection that ends without Terminate, lost or dropped, has its
transaction rolled back by the server. A connection lost, by a failure or a timeout, says so by
`IsLost`, and fails each later call.

The server's last reply is read before the end of the stream, though
requests were sent behind it: an Error that fails the connection, as a
refusal before Hello or of a malformed request, is given as the server
sent it, not as 08006, to the request it answers and to each after, and
the stream is then read to its end and closed. After Terminate, requests
sent behind it are answered by nothing (RULES.md D27).

### Cancelling

`Canceller` gives a cancel of the connection's running statement, from
another thread: `CancelAsync` connects to the target again, sends Cancel
with the key Ready gave as the connection's first and only message, and
reads until the server closes. The statement fails with SQLCODE -920,
SQLSTATE TB920. It gives up after 10 seconds, `CancelWithin`, or the
limit `within` gives. A Cancel names the session, not a statement, and
the server cancels whatever the session runs as it arrives, and nothing
if it runs nothing. So the connection writes no request while a Cancel
of its own is in flight, and a statement begun after the Cancel ended is
never cancelled by it; the connection goes on after a cancel, the
statement cancelled failing as said (RULES.md D38).

`CancelAsync`, called directly, cancels whatever statement the session
runs when the Cancel arrives, not the statement the program meant. A
program calls it only while its own statement runs: called after that
statement ended, it cancels the next one, a pool's next borrower's among
them. A command's or batch's `Cancel` and a command's time limit check
this themselves and send a Cancel only while their own statement runs,
so a program that cancels through them never cancels another statement.

## ERRORS

| SQLSTATE | SQLCODE | When |
|---|---|---|
| 28000 | -919 | A password or SCRAM over plain TCP, unless SCRAM is asked in the clear; a SCRAM exchange refused; the server's refusal of the login |
| 08001 | -919 | Connection attributes past the protocol's bounds, before any connection is made |
| 08004 | -919 | The server refuses the protocol's version, or refuses before it reads Hello, as past its connections, its one Error read even where Hello could not be written; or refuses the login, or a `ChangeUserAsync`, as the database is opened again during it: connect again. Of a login, `IsTransient` is true, and several servers' connecting tries the next |
| 08T01 | -919 | The server refuses the connection, not to be retried, while its database is held REFUSED: at login in place of Ready, or in reply to a session's next request. Given whole as the server told it; connecting to several servers ends at once, the next not tried, and `IsTransient` is false |
| 08007 | -922 | A COMMIT in doubt: its outcome is unknown, the connection lost. Given whole to the program, which decides; the driver never sends the COMMIT again or replays the transaction, no host is tried for it, and `IsTransient` is false |
| 53100 | -918 | The server refuses the login while the database waits for room under its STORAGE.MAX_BYTES: connecting by settings passes to the next host and makes no round again for it; of a statement, an ordinary failure, the connection kept |
| 08T03 | -919 | A node of a cluster that does not write the range the settings name sends the connection on, the address of the node that does in its detail: connecting by settings connects to it at once, as far as three times in a row, then the next host |
| 08T05 | -919 | A node of a cluster serving several ranges with no default range refuses a connection that names no range and no database, its message naming the ranges it serves: given as the server told it, the next host tried, not transient |
| 08T02 | -919 | The server refuses the login while its database is opened again in place, as a replica's node starts, is deposed or takes over, or while a replica's database made anew, or whose log was lost, awaits its group's state; it passes once the database is open. `IsTransient` is true, and connecting by settings makes its round of the hosts again within the connect timeout |
| TBS01, TBR04 | -917 | The server's database serves nothing more, its store taken by a newer opener or the member removed from its group: the connection lost, its stream closed at once, nothing sent again; connecting by settings takes the server as gone |
| 08006 | -919 | No connection made, or no answer, in time; TLS refused, saying why; a reply past `MaxBody`; a malformed frame; Ready before the server proved itself to SCRAM; a read timeout set on a connection over a stream given to `OpenAsync` |
| TB916 | -916 | A value the client cannot take, in a frame read whole: its request's alone, the connection kept |
| 40002 | -913 | `TerminateAsync`: the commit at the session's end failed |
| (the server's) | | `CloseAsync`: the ROLLBACK of a transaction open failed, the connection kept |
| TB910 | -910 | A null where a value is needed; `MaxBody` longer than .NET's longest array |

A failure the server sends at login is given whole, with its diagnostics,
and ends the connection: one of class 08 but 08003, or of class 28.

## EXAMPLES

See [Connecting](../user/02-connecting.md), whose programs connect by
each target and mechanism, and print what they are told, and
[Transactions](../user/05-transactions.md), which resets a session and
changes its user.

## STANDARD

[PROTOCOL The Native Protocol], [PROTOCOL Opening a connection],
[PROTOCOL Mechanisms], [PROTOCOL Capabilities], [PROTOCOL Hello 'H'],
[PROTOCOL Ready 'R'], [PROTOCOL Status 'T'], [PROTOCOL Error 'E'],
[PROTOCOL Cancel 'Z'], [PROTOCOL Terminate 'X'], [PROTOCOL Ping 'G'],
[PROTOCOL Reset 'W'], [PROTOCOL ChangeUser 'U'] and [PROTOCOL Notice 'N'] of
[The Native Protocol](https://github.com/turborel/turborel/blob/main/doc/client/05-protocol.md);
[CLIENT Connecting], [CLIENT Timeouts], [CLIENT What a connection asks
for], [CLIENT What the server tells], [CLIENT The SCRAM key cache],
[CLIENT Running statements] and [CLIENT Controlling the session] of
[The Client Library](https://github.com/turborel/turborel/blob/main/doc/client/03-library.md).

## SEE ALSO

[Connecting](../user/02-connecting.md), [Errors](30-errors.md),
[Appendix B: Errors](../appendix/b-errors.md).
