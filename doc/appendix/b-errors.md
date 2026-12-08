# Appendix B: Errors

[Contents](README.md)

Every failure reaches a program as a `TurborelException`, with its
SQLCODE and SQLSTATE ([Errors](../client/30-errors.md)).

## The driver's own failures

When the driver fails something itself, rather than giving the server's
failure, it uses the codes every Turborel driver uses, those
turborel-client gives the same case:

| SQLSTATE | SQLCODE | When |
|---|---|---|
| 08006 | -919 | A malformed frame, cut short, with bytes after its last field or of a kind not known; a frame too long, a reply out of place, the connection lost or timed out, TLS refused; a method of a capability not granted, the connection kept; a read timeout set on a connection its maker bounds |
| 28000 | -919 | A secret mechanism, a password or SCRAM, over plain TCP; a SCRAM exchange refused, as channel binding required and impossible, or a server that does not prove itself |
| TB910 | -910 | The API misused where turborel-client has no such case: a null where a value is needed; a large object's stream asked to seek; a delimiter not one ASCII character other than a quote or a line break; in the standard API, each misuse ADO.NET's providers answer with `InvalidOperationException`, as a command run on a closed connection or while a reader is open, a reader read before its first row, a transaction begun while one is, or a database changed (RULES.md D17) |
| 22000 | -301 | A value to send of a .NET type the protocol does not carry; a large object that came whole freed or held; an import's input that cannot be read or does not fit the columns, a transaction active, or a table not named right |
| 22003, 22032 | -301 | JSON text that is no JSON text, or a number out of range |
| 2200N | -301 | XML text that is not well-formed content |
| TB916 | -916 | A value read from the server that the client cannot take, in a frame read whole: a length's units or a truth value other than 0 or 1, damaged JSON, a Complete's condition that cannot be read, value tags 18 and 19. Its request fails, the rest of its replies read past first, and the connection goes on |
| 0A000 | -900 | A JSON value nested deeper than 128, or longer than 256 MiB: one to send refused before it is sent; one read, its request failed as TB916's is |

Two codes changed at milestone M3, to these: a null argument, which was
.NET's `ArgumentNullException`, and a value of a type the protocol does
not carry, which was SQLCODE -921 and SQLSTATE 07006.

## The server's failures

A failure the server sends keeps its SQLCODE and SQLSTATE. Its class,
the SQLSTATE's first two characters, says what failed, as the SQL
standard and Turborel's manual define it; among them:

| Class | What | The connection |
|---|---|---|
| 01 | A warning, as a statement's condition or a notice, as 01T03 before Ready of a default role passed over | kept |
| 02 | No data | kept |
| 07 | Dynamic SQL, as 07001 for values not one for each parameter | kept |
| 08 | A connection exception | lost, but 08003, which names another connection, as a debugger's attach to an ID it may not debug; 08004 of a login, as the database is opened again during it, is transient, `IsTransient` true: connect again; 08006 of a session of an earlier service, as of any connection lost; 08T01, not to be retried, ends connecting to several servers at once; 08007, a commit in doubt, its outcome unknown, is given whole and never sent again, `IsTransient` false, so the program decides; 08T03 sends a connection on to the node that writes its range, which connecting by settings follows, as far as three times; 08T05, a node of several ranges with no default range refusing a connection that names no range and no database, its message naming the ranges, is passed for the next host and is not transient; 08T02 of a login, while the database is opened again in place, or a replica's database made anew, or whose log was lost, awaits its group's state, is transient too, and connecting by settings makes its round again within the connect timeout |
| 22 | A data exception | kept |
| 23 | A constraint violated | kept |
| 24 | An invalid cursor state | kept |
| 25 | An invalid transaction state, as 25001 of SET ROLE in an active transaction, 25006 of a change in a read-only one, and 25007 of a transaction over ranges whose branch on another range would change both definitions and rows | kept, the transaction as the failure's flag says |
| 26 | An invalid statement name | kept |
| 28 | Invalid authorization, as 28000 of credentials refused or of a user dropped mid-session, or 28T02 of a compute node's certificate bound to other ranges | lost of SQLCODE -919, as at login and of a session whose user was dropped, and of a ChangeUser refused; kept of a statement's, of another SQLCODE, as 28T02 and SET SESSION AUTHORIZATION's 28000, both -104 (RULES.md D35) |
| 42 | A syntax error or access rule violated, run or prepared | kept |
| 53 | Insufficient resources, as 53100 the disk full: of a login, the database waiting for room under its STORAGE.MAX_BYTES, passed for the next host with no round again | kept, of a statement; a login refused is lost, as every one is |
| 40 | A transaction rolled back, as 40001 a serialization failure: the transaction ended, whatever the failure's flag says, never run again on the driver's own; ADO.NET has no class of its own for it, so it is a `TurborelException` of its SQLSTATE | kept |
| TB | Turborel's own, as TB920 for a statement cancelled, TBD01 for a debugger's request its target's state does not allow, TB911 a conflict that undid the statement alone, the transaction going on, TB918 a budget or limit spent, and TB910, TB912, TB914, TB915 and TB916 given whole as the server sent them; none sent again | kept |
| TBS01, TBR04 | A database whose store a newer opener took, or a member removed from its replica group: it serves nothing until stopped | lost, its stream closed at once, the server taken as gone by the settings that reached it, so their later connections, a pool's among them, pass it for the next host (RULES.md D32) |

## STANDARD

[PROTOCOL Error 'E'] and [PROTOCOL Errors and notices] of
[The Native Protocol](https://github.com/turborel/turborel/blob/main/doc/client/05-protocol.md).

## SEE ALSO

[Errors](../client/30-errors.md),
[Errors and Diagnostics](../user/10-errors.md).
