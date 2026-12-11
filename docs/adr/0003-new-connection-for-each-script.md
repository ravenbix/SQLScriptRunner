# Each Script runs on a new connection

In a Run, a worker opens a new connection for each Script and closes it when the Script ends. A worker that keeps one connection for the Run passes session state to a later Script: the database after `USE`, `SET` options such as `SET NOEXEC ON`, an open transaction and temp tables. With parallelism above 1 the later Script is not predictable, so the same folder could give different results. A new connection gives each Script the target database and the default options, and rolls back a transaction that the Script left open.

## Considered Options

- **One connection for each worker for the Run.** We did this first (Force stop decision), and dropped it for the reason above.
- **Connection pool with its reset.** Dropped: Force stop closes the connection to end the session, which needs `Pooling=false`. A possible way around this is `SqlConnection.ClearPool` before the close. It is not tested. Look at it again if users report slow Runs of many short Scripts.

## Consequences

- A Script cannot use a temp table or a `SET` option from an earlier Script, also with parallelism 1.
- The Executor seam has one session for each Script, not for each worker.
- Each Script pays the connect time. We accept this cost. Measured on the emulated dev server (SQL login): approximately 42 logins each second, so 10,000 Scripts add approximately 9.5 minutes at parallelism 2 and 4 minutes at parallelism 8 and 32. This is an upper bound for a local server.
- On Windows, approximately 68 new connections each second for 4 minutes uses all client ports. There is no throttle. A connect failure is an ordinary failed Script.
