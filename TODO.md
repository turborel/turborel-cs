# TODO

Open work, by milestone. The milestones and their items are the same in
every Turborel driver, and each item names the rows of
[CONFORMANCE.md](CONFORMANCE.md) it marks done. An item covers only the
rows CONFORMANCE.md still marks "not yet"; one whose rows are all done
leaves this file, and git keeps its history. How the driver is built is
in [RULES.md](RULES.md).

Code never cites this file (R-DOC-5).

[M1 Codec](#m1-codec) · [M2 Connect](#m2-connect) ·
[M3 Statements](#m3-statements) ·
[M4 Large objects and bulk](#m4-large-objects-and-bulk) ·
[M5 Settings](#m5-settings) · [M6 Throughput](#m6-throughput) ·
[M7 Standard API](#m7-standard-api) · [M8 Parity audit](#m8-parity-audit)

---

## M1 Codec

- Hello's database and role, and ChangeUser's role, sent as the settings name them: P-TAIL-21, P-TAIL-22.

## M2 Connect

- A refusal before Hello, and one not to be retried: P-OPEN-10, P-OPEN-11, P-ERRN-8.
- The default role passed over, and a role named at login, Reset and ChangeUser: P-OPEN-9, P-HELLO-4, P-RESET-3, P-CHUSER-4, P-ERRN-7, P-CAP-25.
- A database named at login: P-HELLO-3, P-CAP-24.
- TLS 1.3 alone by default, the key exchange groups, and a client certificate held in memory: C-CONN-16, C-CONN-17.

## M3 Statements

Nothing is open.

## M4 Large objects and bulk

Nothing is open.

## M5 Settings

- The settings database, role, tls_least_version and tls_key_exchange, their environment, and the URI's path: C-OPT-22 to C-OPT-26, C-URI-3, C-URI-4.

## M6 Throughput

Nothing is open.

## M7 Standard API

Nothing is open.

## M8 Parity audit

Nothing is open.
