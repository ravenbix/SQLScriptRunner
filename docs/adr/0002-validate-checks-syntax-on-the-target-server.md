# Validate checks syntax on the target server, not with a local parser

Validate has two phases. The local phase does discovery, the size and encoding checks and the Splitter. The server phase sends each Batch one time to the target server with `SET PARSEONLY ON`, on one connection. We chose the server because a Validate error blocks the whole Run: a parser that rejects T-SQL which the server accepts would block a correct Run. If the server's own parser rejects a Batch, that Batch fails in the Run too, so there are no false errors.

## Considered Options

- **Local checks only.** Dropped: the owner wants Validate to find T-SQL syntax errors before the Run.
- **ScriptDom (local parser).** Dropped: it can disagree with the server version, and it adds a dependency. It would work offline.
- **`SET NOEXEC ON`.** Dropped: it compiles against the database as it is now, so a Script that depends on an earlier Script of the same Run gets a false error.

## Consequences

- Validate needs a connection and a sign-in. Without them the result is "Syntax not checked", which is not a pass, and the Run cannot start.
- Validate does not check that objects exist, and it does not check permissions.
- A Script with a local error gets no server check, because its Batches are not reliable.
- The fake Executor needs a syntax-check call, so Validate goes through the Executor seam for the server phase.
