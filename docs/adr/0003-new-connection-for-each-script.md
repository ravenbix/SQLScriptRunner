# Each Script runs on a new connection

In a Run, a worker opens a new connection for each Script and closes it when the Script ends. A worker that keeps one connection for the Run passes session state to a later Script: the database after `USE`, `SET` options such as `SET NOEXEC ON`, an open transaction and temp tables. With parallelism above 1 the later Script is not predictable, so the same folder could give different results. A new connection gives each Script the target database and the default options, and rolls back a transaction that the Script left open.

## Considered Options

- **One connection for each worker for the Run.** We did this first (Force stop decision), and dropped it for the reason above.
- **Connection pool with its reset.** Dropped: Force stop closes the connection to end the session, which needs `Pooling=false`.

## Consequences

- A Script cannot use a temp table or a `SET` option from an earlier Script, also with parallelism 1.
- The Executor seam has one session for each Script, not for each worker.
- Each Script pays the connect time. This is not measured yet.
