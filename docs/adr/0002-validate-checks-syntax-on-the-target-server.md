# Validate checks syntax on the target server, not with a local parser

Validate has two phases. The local phase does discovery, the size and encoding checks and the Splitter. The server phase sends each Batch one time to the target server with `SET PARSEONLY ON`, on one connection. We chose the server because a Validate error blocks the whole Run: a parser that rejects T-SQL which the server accepts would block a correct Run. Validate gives an error only when the server is sure about the Script (an error of class 15). Each other server answer is a Validate warning, which does not block.

## Considered Options

- **Local checks only.** Dropped: the owner wants Validate to find T-SQL syntax errors before the Run.
- **ScriptDom (local parser).** Dropped: it can disagree with the server version, and it adds a dependency. It would work offline.
- **`SET NOEXEC ON` alone.** Dropped: it compiles against the database as it is now, so a Script that depends on an earlier Script of the same Run gets a false error.
- **A delayed Validate for one Script, done by the worker immediately before the Script runs.** Dropped for v1: it needs a stored mark, a new worker step and an exception to "no Run starts with an error". Its one gain is a syntax error found after a `USE` of a database that the same Run makes.

## Consequences

- Validate needs a connection and a sign-in. Without them the result is "Syntax not checked", which is not a pass, and the Run cannot start.
- **A Batch that contains `SET PARSEONLY OFF` executes under `SET PARSEONLY ON`, and so do all later Batches.** The local phase gives a Validate error for each Batch with a `PARSEONLY` token outside a string, a comment or a bracketed identifier, and such a Script never goes to the server. As a second guard, Validate sends `SET NOEXEC ON` as its own Batch before `SET PARSEONLY ON`.
- Validate does not check that objects exist, and it does not check permissions. The exception is `USE`: the server gives error 911 or 916 for a database that does not exist or gives no access, also when an earlier Script of the Run makes it. These two errors are a Validate warning, and they hide the other errors of their Batch.
- A server error of another class with the connection still open (for example 701, not enough memory for a very large Batch) is a Validate warning: the server could not check the Batch.
- The server returns only some of the errors in a Batch. Only the first is sure.
- `SET QUOTED_IDENTIFIER` stays on the Validate connection, so Validate sends `SET QUOTED_IDENTIFIER ON` before the Batches of each Script.
- Known limit: `USE` does not change the database during Validate. The Batches after a `USE` of a database with a different compatibility level are parsed with the level of the target database.
- The server counts lines by LF only, relative to the Batch text. The Splitter counts file lines the same way.
- A Script with a local error gets no server check, because its Batches are not reliable.
- The fake Executor needs a syntax-check call, so Validate goes through the Executor seam for the server phase.
