# ScriptRunner is the Core's single interface, and Store stays internal

The App uses the Core only through `ScriptRunner`. `Store` holds all the SQLite access, and it is `internal` to the Core. Approximately 10 `ScriptRunner` members only send the call on to `Store`, for example `Connections`, `Jobs`, `LastError` and `Appearance`. We keep these members. If we delete them, the App must use `Store` directly, and the SQL access then moves into the App. The complexity does not go away; it only moves. The members cost little, and the App and its tests get one interface into the Core.

## Considered Options

- **Delete the forwarding members and make `Store` public**: `ScriptRunner` gets smaller, but the App can then write to the database without the Core's rules, and there is no longer one interface to test the Core through.
