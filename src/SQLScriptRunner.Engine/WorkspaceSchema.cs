namespace SQLScriptRunner.Engine;

internal static class WorkspaceSchema
{
    // Entry N upgrades a Workspace from schema version N to N + 1. Until the first release, change entry 0 in place.
    // Times: INTEGER, Unix milliseconds, UTC.
    public static readonly string[] Migrations =
    [
        """
        -- Exactly one row. Workspace.Create adds it.
        CREATE TABLE workspace_setting (
          id                  INTEGER PRIMARY KEY CHECK (id = 1),
          workspace_id        TEXT NOT NULL,
          default_parallelism INTEGER NOT NULL DEFAULT 2  CHECK (default_parallelism >= 1),
          history_run_count   INTEGER NOT NULL DEFAULT 20 CHECK (history_run_count BETWEEN 1 AND 1000)
        ) STRICT;

        -- Never holds a password. The soft delete keeps old Runs readable.
        CREATE TABLE connection (
          id                       INTEGER PRIMARY KEY,
          name                     TEXT NOT NULL,
          server                   TEXT NOT NULL,
          database                 TEXT NOT NULL,
          auth_mode                TEXT NOT NULL CHECK (auth_mode IN ('sql', 'entra', 'windows')),
          login                    TEXT,                       -- SQL Server login or Entra account hint
          display_warning          INTEGER NOT NULL DEFAULT 0,
          default_parallelism      INTEGER CHECK (default_parallelism >= 1),  -- NULL = use the Workspace setting
          trust_server_certificate INTEGER NOT NULL DEFAULT 0,
          use_keystore             INTEGER NOT NULL DEFAULT 0,
          deleted_at               INTEGER                     -- NULL = not deleted
        ) STRICT;

        CREATE TABLE job (
          id                   INTEGER PRIMARY KEY,
          name                 TEXT NOT NULL,
          script_folder        TEXT NOT NULL,              -- relative to the Workspace file where possible
          connection_id        INTEGER NOT NULL REFERENCES connection (id),
          parallelism          INTEGER CHECK (parallelism >= 1),  -- NULL = use the Connection default
          folder_by_folder     INTEGER NOT NULL DEFAULT 0,
          failure_mode         TEXT NOT NULL DEFAULT 'stop' CHECK (failure_mode IN ('stop', 'continue')),
          deadlock_retry_count INTEGER NOT NULL DEFAULT 2 CHECK (deadlock_retry_count >= 0),
          time_limit_minutes   INTEGER CHECK (time_limit_minutes >= 1),  -- NULL = no time limit
          file_size_limit_mb   INTEGER NOT NULL DEFAULT 50 CHECK (file_size_limit_mb >= 1),
          fallback_encoding    TEXT NOT NULL DEFAULT 'windows-1252'
        ) STRICT;

        -- A snapshot of the target and the settings at Run start.
        CREATE TABLE run (
          id                   INTEGER PRIMARY KEY,
          job_id               INTEGER NOT NULL REFERENCES job (id) ON DELETE CASCADE,
          connection_id        INTEGER NOT NULL REFERENCES connection (id),
          server               TEXT NOT NULL,
          database             TEXT NOT NULL,
          login                TEXT,
          script_folder        TEXT NOT NULL,
          folder_by_folder     INTEGER NOT NULL,
          machine_name         TEXT NOT NULL,
          display_warning      INTEGER NOT NULL,
          parallelism          INTEGER NOT NULL,
          failure_mode         TEXT NOT NULL,
          deadlock_retry_count INTEGER NOT NULL,
          time_limit_minutes   INTEGER,
          fallback_encoding    TEXT NOT NULL,
          created_at           INTEGER NOT NULL
        ) STRICT;
        CREATE INDEX run_job ON run (job_id);

        -- One row for each Script in a Run.
        CREATE TABLE run_script (
          id                INTEGER PRIMARY KEY,
          run_id            INTEGER NOT NULL REFERENCES run (id) ON DELETE CASCADE,
          ordinal           INTEGER NOT NULL,
          path              TEXT NOT NULL,                 -- relative
          state             TEXT NOT NULL DEFAULT 'pending' CHECK (state IN
                              ('pending', 'running', 'succeeded', 'failed', 'interrupted', 'resolved_manually', 'skipped')),
          attempt           INTEGER NOT NULL DEFAULT 0,
          hash              BLOB,                          -- the hash that ran
          started_at        INTEGER,
          ended_at          INTEGER,
          rows_affected     INTEGER,
          failed_batch      INTEGER,
          failed_line       INTEGER,
          go_repetition     INTEGER,
          error_number      INTEGER,
          mark_note         TEXT,                          -- the mark type is the state
          marked_at         INTEGER,
          hash_at_mark      BLOB,
          state_before_mark TEXT,
          confirmed_hash    BLOB,                          -- Changed Script; empty = the file is missing
          confirmed_at      INTEGER,
          UNIQUE (run_id, ordinal)
        ) STRICT;

        CREATE TABLE run_message (
          id            INTEGER PRIMARY KEY,
          run_script_id INTEGER NOT NULL REFERENCES run_script (id) ON DELETE CASCADE,
          attempt       INTEGER NOT NULL,
          batch         INTEGER NOT NULL,
          line          INTEGER NOT NULL,
          number        INTEGER NOT NULL,
          severity      INTEGER NOT NULL,
          text          TEXT NOT NULL,
          rows_affected INTEGER,                           -- NULL = a message; a value = a rows-affected count
          at           INTEGER NOT NULL
        ) STRICT;
        CREATE INDEX run_message_script ON run_message (run_script_id);

        -- The run log: mark and undo events, the stop cause, the Changed Script confirmation.
        CREATE TABLE run_note (
          id            INTEGER PRIMARY KEY,
          run_id        INTEGER NOT NULL REFERENCES run (id) ON DELETE CASCADE,
          run_script_id INTEGER REFERENCES run_script (id) ON DELETE CASCADE,
          kind          TEXT NOT NULL,
          note          TEXT,
          at            INTEGER NOT NULL
        ) STRICT;
        CREATE INDEX run_note_run ON run_note (run_id);
        """,
    ];
}
