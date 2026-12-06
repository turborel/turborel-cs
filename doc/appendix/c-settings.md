# Appendix C: Settings

[Contents](README.md)

Every connection setting, by its name in `ConnectionOptions`, a URI's
query and the service file, and its environment variable, if it has one
([Settings](../client/26-settings.md)), then the settings of a pool.

| Setting | Variable | What it says | Default |
|---|---|---|---|
| `host` | TURBOREL_HOST | The servers, comma-separated: `name`, `name:port`, `[address]:port`, or a Unix socket's or named pipe's path | `localhost` |
| `port` | TURBOREL_PORT | The port of each host that carries none: one for all, or one each | 7422 |
| `user` | TURBOREL_USER | The user to connect as | none: it must be given |
| `password` | TURBOREL_PASSWORD | The user's password | the password file's |
| `tls_mode` | TURBOREL_TLS_MODE | `disable`, `prefer`, `require`, `verify-ca` or `verify-full` | `verify-full` |
| `channel_binding` | | `disable`, `prefer` or `require` | `require` for SCRAM over TLS `verify-ca` or `verify-full` verifies, else `prefer` |
| `application_name` | TURBOREL_APPLICATION_NAME | The program's name, sent as the connection attribute `application`, at most 1024 bytes, longer refused with 08001 before any host is tried | none |
| `connect_timeout` | TURBOREL_CONNECT_TIMEOUT | Whole seconds each step of connecting waits; 0 for no limit | 30 |
| `service` | TURBOREL_SERVICE | The section of the service file to read | none |
| `service_file` | TURBOREL_SERVICE_FILE | The service file | `~/.turborel_service.conf` |
| `passfile` | TURBOREL_PASSFILE | The password file | `~/.turborel_pass` |
| `target` | | `any`, `read-write` or `read-only` | `any` |
| `load_balance` | | `disable`, the hosts tried in order, or `random` | `disable` |
| `tls_roots` | TURBOREL_TLS_ROOTS | A PEM file of the certificate authorities trusted | none |
| `tls_system_roots` | | `true` to trust the platform's authorities too | `false` |
| `tls_certificate`, `tls_key` | | PEM files of the client's certificate chain and key, to present | none |
| `server_name` | | The name the server's certificate is checked against | the host's |
| `tls_least_version` | | `1.2` or `1.3`, the least version of TLS taken; macOS's .NET speaks `1.3` only with `System.Net.Security.UseNetworkFramework` on | `1.3` |
| `tls_key_exchange` | | The key exchange groups, by commas, in order, checked; the platform's TLS offers its own | `X25519MLKEM768,X25519,SECP256R1,SECP384R1` |
| `database` | TURBOREL_DATABASE | The database, of those the server serves, an identifier *(extension)*; a URI's path names it too | none, the server's default |
| `role` | TURBOREL_ROLE | The role the session sets as it signs in, as SET ROLE of it would *(extension)* | none, the user's default role |
| `range` | TURBOREL_RANGE | The range of a cluster the connection is for, a whole number from 1; a node that does not write it sends the connection on to the node that does *(extension)* | none |

The layers, each setting taken from the first that has it: the
program's options or URI; the service file's section; the environment;
the defaults. A variable set but empty gives nothing.

## A pool's settings

A pool's settings are its `PoolConfig` ([Pools](../client/28-pools.md)).

| `PoolConfig` | What it says | Default |
|---|---|---|
| `Max` | The most connections made at once, handed out and idle | 10 |
| `MaxIdle` | The most kept idle | 10 |
| `IdleTimeout` | How long one may stay idle | 10 minutes |
| `MaxLifetime` | How long one lives from when it was made | 1 hour |
| `Wait` | How long `GetAsync` waits for one to come back | 30 seconds |
| `Check` | Whether an idle connection is checked to answer before it is handed out | yes |
| `Reset` | Statements run as each comes back, after the pool's own | none |

In the standard API's connection string, a pool's settings are keys of
their own, beside the connection's
([TurborelFactory](../client/08-api-factory.md)):

| Key | `PoolConfig` |
|---|---|
| `pooling` | whether there is a pool: `true` or `false` |
| `pool_max` | `Max` |
| `pool_max_idle` | `MaxIdle` |
| `pool_idle_timeout` | `IdleTimeout`, whole seconds, 0 for no limit |
| `pool_max_lifetime` | `MaxLifetime`, whole seconds, 0 for no limit |
| `pool_wait` | `Wait`, whole seconds |
| `pool_check` | `Check`: `true` or `false` |

## STANDARD

[CLIENT Where settings come from] and [CLIENT Pools] of
[Connection Settings, Pipelines and Pools](https://github.com/turborel/turborel/blob/main/doc/client/04-library-connections.md).

## SEE ALSO

[Settings](../user/09-settings.md), [Settings](../client/26-settings.md).
