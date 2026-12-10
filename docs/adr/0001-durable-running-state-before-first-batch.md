# A Script is durably "running" before its first Batch is sent

One writer task owns all Run state writes to the Workspace. It takes every queued event, writes them in one transaction and then releases the waiting workers (group commit, no timer). A worker waits for its Script's "running" state to be durable before it sends the first Batch, and for the result to be durable before it takes the next Script. We chose this because crash detection marks only "running" Scripts as Interrupted: a Script that touched the server while the file still says "pending" would run again on Resume with no sign to the user.

The Workspace uses `journal_mode=WAL` and `synchronous=NORMAL`, so a reader does not block the writer.

## Considered Options

- **Timer batches (flush each 250 ms or 1,000 ms), workers do not wait.** Dropped: a kill left 24 to 597 Scripts that ran on the server recorded as pending.
- **Group commit, workers do not wait.** Dropped: same speed in a real Run, but a kill can still leave a started Script as pending, and the queue has no limit.
- **Each worker commits each event.** Dropped: safe, but 5 times slower in WAL and 90 times slower with a rollback journal.
- **Rollback journal.** Dropped: a reader blocks each commit; the measured Run took 25 s in place of 13 s.

## Consequences

- The wait costs a worker about 0.05 ms (p50) to 0.4 ms (p99). With a real Executor the server is the limit, not SQLite.
- After a crash, `-wal` and `-shm` files sit next to the Workspace file and must stay with it.
- WAL is not safe on a network share. The app warns on network storage and does not block it.
- With `synchronous=NORMAL`, a power loss can lose the last commits. It cannot corrupt the file.
