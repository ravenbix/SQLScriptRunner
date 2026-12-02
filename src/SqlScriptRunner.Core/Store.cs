using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SqlScriptRunner.Core;

/// <summary>The tool's local SQLite database.</summary>
internal sealed class Store
{
    // Until version 1 ships, a schema change edits this one migration. After that, append new ones; never edit a shipped one.
    // PRAGMA user_version holds how many have run.
    private static readonly string[] Migrations =
    [
        """
        -- Global defaults: one row. Appearance is System, Light or Dark.
        create table settings (
            id integer primary key check (id = 1),
            threads integer not null default 4,
            stop_on_failure integer not null default 1,
            validate_before_running integer not null default 1,
            appearance text not null default 'System');
        insert into settings (id) values (1);

        -- sign_in is SqlLogin or Windows; login is empty for Windows. protected_password is the remembered password,
        -- encrypted by the ISecretStore; null when it is not remembered. A null Override follows the Global default.
        create table connection (
            id integer primary key,
            name text not null,
            server text not null,
            sign_in text not null default 'SqlLogin',
            login text not null,
            default_database text not null,
            protected_password blob,
            trust_server_certificate integer not null default 0,
            threads integer,
            stop_on_failure integer,
            validate_before_running integer);

        -- file_pattern uses '/'. A null Override follows the Connection's, else the Global default.
        -- last_error is the Pass error to review, kept until the user dismisses it. Jobs are listed by activity:
        -- a counter bumped when a Job is added, edited or started.
        create table job (
            id integer primary key,
            name text not null,
            connection_id integer not null references connection(id),
            database text not null,
            folder text not null,
            file_pattern text not null default '*.sql',
            include_subfolders integer not null default 1,
            threads integer,
            stop_on_failure integer,
            validate_before_running integer,
            last_error text,
            activity integer not null default 0);

        -- A path relative to the Job's folder, with '/'.
        create table exclusion (
            job_id integer not null references job(id) on delete cascade,
            path text not null,
            primary key (job_id, path));

        -- An Execution records the Connection, Job fields and resolved settings it started with, so Resume and Rerun selected
        -- use them even after the Job or Connection changes. number counts the Job's Executions from 1. result is null while
        -- a Pass is in progress. connection_id has no foreign key: the Connection can be deleted once no Job uses it.
        create table execution (
            id integer primary key,
            job_id integer not null references job(id),
            number integer not null,
            connection_id integer not null,
            connection_name text not null,
            server text not null,
            sign_in text not null,
            login text not null,
            trust_server_certificate integer not null,
            database text not null,
            folder text not null,
            file_pattern text not null,
            include_subfolders integer not null,
            threads integer not null,
            stop_on_failure integer not null,
            validate_before_running integer not null,
            result text,
            unique (job_id, number));

        -- The Execution's script list, fixed when it starts, in run order.
        create table script (
            execution_id integer not null references execution(id),
            ordinal integer not null,
            path text not null,
            primary key (execution_id, ordinal));

        -- kind is Start, Resume or RerunSelected. server_name and database_name are the Target: @@SERVERNAME and DB_NAME()
        -- as the server reported them when the Pass connected.
        create table pass (
            execution_id integer not null references execution(id),
            number integer not null,
            kind text not null,
            started_at text not null,
            os_user text not null,
            server_login text not null,
            server_name text not null,
            database_name text not null,
            result text,
            primary key (execution_id, number));

        -- One try at a Script within a Pass. A Script's status is its latest Attempt's. messages holds at most 1 MB.
        create table attempt (
            execution_id integer not null,
            ordinal integer not null,
            pass integer not null,
            status text not null,
            error text,
            started_at text,
            duration_ticks integer,
            messages text not null default '',
            primary key (execution_id, ordinal, pass),
            foreign key (execution_id, ordinal) references script(execution_id, ordinal),
            foreign key (execution_id, pass) references pass(execution_id, number));
        """,
    ];

    private readonly string connectionString;

    public Store(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // No pooling, so the file is not held open between calls.
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();
        Migrate();
    }

    private void Migrate()
    {
        using var db = Open();
        var version = (long)Command(db, "pragma user_version").ExecuteScalar()!;
        for (var i = (int)version; i < Migrations.Length; i++)
        {
            using var tx = db.BeginTransaction();
            Command(db, Migrations[i]).ExecuteNonQuery();
            Command(db, $"pragma user_version = {i + 1}").ExecuteNonQuery();
            tx.Commit();
        }
    }

    public Connection AddConnection(string name, string server, string login, string defaultDatabase, bool trustServerCertificate, SignIn signIn)
    {
        using var db = Open();
        var id = Insert(db, """
            insert into connection (name, server, login, default_database, trust_server_certificate, sign_in) values ($0, $1, $2, $3, $4, $5)
            """, name, server, login, defaultDatabase, trustServerCertificate, signIn.ToString());
        return new Connection(id, name, server, login, defaultDatabase, trustServerCertificate, signIn);
    }

    public List<Connection> Connections(long? id = null)
    {
        using var db = Open();
        using var reader = Command(db, """
            select id, name, server, login, default_database, trust_server_certificate, sign_in, protected_password is not null,
                threads, stop_on_failure, validate_before_running
            from connection where $0 is null or id = $0 order by name
            """, id).ExecuteReader();
        var list = new List<Connection>();
        while (reader.Read())
            list.Add(new Connection(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetBoolean(5), Enum.Parse<SignIn>(reader.GetString(6)), reader.GetBoolean(7), ReadOverrides(reader, 8)));
        return list;
    }

    /// <summary>Saves every field except the remembered password; <see cref="SetProtectedPassword"/> saves that.</summary>
    public void UpdateConnection(Connection connection)
    {
        using var db = Open();
        Command(db, """
            update connection set name = $1, server = $2, login = $3, default_database = $4, trust_server_certificate = $5, sign_in = $6,
                threads = $7, stop_on_failure = $8, validate_before_running = $9
            where id = $0
            """,
            connection.Id, connection.Name, connection.Server, connection.Login, connection.DefaultDatabase, connection.TrustServerCertificate,
            connection.SignIn.ToString(), connection.Overrides.Threads, connection.Overrides.StopOnFailure, connection.Overrides.ValidateBeforeRunning)
            .ExecuteNonQuery();
    }

    /// <summary>Saves the encrypted password. Null deletes it.</summary>
    public void SetProtectedPassword(long connectionId, byte[]? protectedPassword)
    {
        using var db = Open();
        Command(db, "update connection set protected_password = $1 where id = $0", connectionId, protectedPassword).ExecuteNonQuery();
    }

    public byte[]? ProtectedPassword(long connectionId)
    {
        using var db = Open();
        return Command(db, "select protected_password from connection where id = $0", connectionId).ExecuteScalar() as byte[];
    }

    /// <summary>Deletes the Connection. Returns false, deleting nothing, while a Job uses it.</summary>
    public bool DeleteConnection(long id)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (Command(db, "select 1 from job where connection_id = $0", id).ExecuteScalar() is not null) return false;
        Command(db, "delete from connection where id = $0", id).ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    public Job AddJob(string name, long connectionId, string database, string folder)
    {
        using var db = Open();
        var id = Insert(db, $"insert into job (name, connection_id, database, folder, activity) values ($0, $1, $2, $3, {NextActivity})",
            name, connectionId, database, folder);
        return new Job(id, name, connectionId, database, folder);
    }

    public List<Job> Jobs(long? id = null)
    {
        using var db = Open();
        using var reader = Command(db, """
            select id, name, connection_id, database, folder, file_pattern, include_subfolders, threads, stop_on_failure, validate_before_running
            from job where $0 is null or id = $0 order by activity desc, id desc
            """, id).ExecuteReader();
        var list = new List<Job>();
        while (reader.Read())
            list.Add(new Job(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.GetString(4),
                reader.GetString(5), reader.GetBoolean(6), Overrides: ReadOverrides(reader, 7)));
        var exclusions = new List<(long JobId, string Path)>();
        using (var rows = Command(db, "select job_id, path from exclusion where $0 is null or job_id = $0 order by path", id).ExecuteReader())
            while (rows.Read()) exclusions.Add((rows.GetInt64(0), rows.GetString(1)));
        return list.Select(job => job with { Exclusions = exclusions.Where(e => e.JobId == job.Id).Select(e => e.Path).ToList() }).ToList();
    }

    public void UpdateJob(Job job)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Command(db, "delete from exclusion where job_id = $0", job.Id).ExecuteNonQuery();
        // Matching ignores case but the primary key does not: keep one row per file.
        foreach (var path in job.Exclusions.Distinct(StringComparer.OrdinalIgnoreCase))
            Command(db, "insert into exclusion (job_id, path) values ($0, $1)", job.Id, path).ExecuteNonQuery();
        Command(db, $"""
            update job set name = $1, connection_id = $2, database = $3, folder = $4, file_pattern = $5, include_subfolders = $6,
                threads = $7, stop_on_failure = $8, validate_before_running = $9, activity = {NextActivity}
            where id = $0
            """,
            job.Id, job.Name, job.ConnectionId, job.Database, job.Folder, job.FilePattern, job.IncludeSubfolders,
            job.Overrides.Threads, job.Overrides.StopOnFailure, job.Overrides.ValidateBeforeRunning).ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>Adds a Job with the same definition, Exclusions and Overrides under a new name. Returns its id.</summary>
    public long CopyJob(long id, string name)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var copy = Insert(db, $"""
            insert into job (name, connection_id, database, folder, file_pattern, include_subfolders, threads, stop_on_failure,
                validate_before_running, activity)
            select $1, connection_id, database, folder, file_pattern, include_subfolders, threads, stop_on_failure,
                validate_before_running, {NextActivity}
            from job where id = $0
            """, id, name);
        Command(db, "insert into exclusion (job_id, path) select $1, path from exclusion where job_id = $0", id, copy).ExecuteNonQuery();
        tx.Commit();
        return copy;
    }

    /// <summary>Deletes the Job, its Exclusions and its Executions. Returns false, deleting nothing, while it has an Active pass.</summary>
    public bool DeleteJob(long id)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (!DeleteExecutions(db, id, null)) return false;
        Command(db, """
            delete from exclusion where job_id = $0;
            delete from job where id = $0;
            """, id).ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    /// <summary>
    /// Deletes the Job's Executions, or only the one with <paramref name="executionId"/>. Returns false, deleting nothing, while one of
    /// them has an Active pass.
    /// </summary>
    public bool DeleteExecutions(long jobId, long? executionId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (!DeleteExecutions(db, jobId, executionId)) return false;
        tx.Commit();
        return true;
    }

    private static bool DeleteExecutions(SqliteConnection db, long jobId, long? executionId)
    {
        const string executions = "select id from execution where job_id = $0 and ($1 is null or id = $1)";
        if (Command(db, $"select 1 from pass where execution_id in ({executions}) and result is null", jobId, executionId)
            .ExecuteScalar() is not null) return false;
        Command(db, $"""
            delete from attempt where execution_id in ({executions});
            delete from pass where execution_id in ({executions});
            delete from script where execution_id in ({executions});
            delete from execution where id in ({executions});
            """, jobId, executionId).ExecuteNonQuery();
        return true;
    }

    /// <summary>
    /// Adds the Connections, except those in <paramref name="reuse"/> (file id to existing id), and the Jobs, in one transaction. A name
    /// that exists, also one added before in this import, gets " (<paramref name="stamp"/>)" added, with a number from the second.
    /// Returns the ids of the added Jobs.
    /// </summary>
    /// <exception cref="InvalidDataException">A Job's Connection is not given; nothing is added.</exception>
    public List<long> Import(IEnumerable<Connection> connections, IReadOnlyDictionary<long, long> reuse, IEnumerable<Job> jobs, string stamp)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var ids = new Dictionary<long, long>(reuse);
        foreach (var c in connections.Where(c => !reuse.ContainsKey(c.Id)))
            ids[c.Id] = Insert(db, """
                insert into connection (name, server, sign_in, login, default_database, trust_server_certificate, threads, stop_on_failure,
                    validate_before_running)
                values ($0, $1, $2, $3, $4, $5, $6, $7, $8)
                """, Unique(db, "connection", c.Name, stamp), c.Server, c.SignIn.ToString(), c.Login, c.DefaultDatabase,
                c.TrustServerCertificate, c.Overrides.Threads, c.Overrides.StopOnFailure, c.Overrides.ValidateBeforeRunning);
        var added = new List<long>();
        foreach (var job in jobs)
        {
            if (!ids.TryGetValue(job.ConnectionId, out var connectionId)) throw new InvalidDataException($"The Connection of the Job {job.Name} is not in the file.");
            var id = Insert(db, $"""
                insert into job (name, connection_id, database, folder, file_pattern, include_subfolders, threads, stop_on_failure,
                    validate_before_running, activity)
                values ($0, $1, $2, $3, $4, $5, $6, $7, $8, {NextActivity})
                """, Unique(db, "job", job.Name, stamp), connectionId, job.Database, job.Folder, job.FilePattern, job.IncludeSubfolders,
                job.Overrides.Threads, job.Overrides.StopOnFailure, job.Overrides.ValidateBeforeRunning);
            foreach (var path in job.Exclusions.Distinct(StringComparer.OrdinalIgnoreCase))
                Command(db, "insert into exclusion (job_id, path) values ($0, $1)", id, path).ExecuteNonQuery();
            added.Add(id);
        }
        tx.Commit();
        return added;
    }

    // Items added earlier in the same import count too, so two that clash get "(stamp)" and "(stamp 2)".
    private static string Unique(SqliteConnection db, string table, string name, string stamp)
    {
        var unique = name;
        for (var n = 1; Command(db, $"select 1 from {table} where name = $0", unique).ExecuteScalar() is not null; n++)
            unique = n == 1 ? $"{name} ({stamp})" : $"{name} ({stamp} {n})";
        return unique;
    }

    public string? LastError(long jobId)
    {
        using var db = Open();
        return Command(db, "select last_error from job where id = $0", jobId).ExecuteScalar() as string;
    }

    public void SetLastError(long jobId, string? error)
    {
        using var db = Open();
        Command(db, "update job set last_error = $1 where id = $0", jobId, error).ExecuteNonQuery();
    }

    private const string NextActivity = "(select coalesce(max(activity), 0) + 1 from job)";

    /// <summary>
    /// Adds the Job's next Execution with its first Pass, every Script Queued. Records the Connection, the Job's fields and the
    /// settings in effect.
    /// </summary>
    public Execution AddExecution(Job job, Connection connection, IReadOnlyList<string> paths, Settings settings, Pass pass)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var id = Insert(db, """
            insert into execution (job_id, number, connection_id, connection_name, server, sign_in, login, trust_server_certificate,
                database, folder, file_pattern, include_subfolders, threads, stop_on_failure, validate_before_running)
            select $0, coalesce(max(e.number), 0) + 1, $1, $2, $3, (select sign_in from connection where id = $1), $4, $5,
                $6, $7, j.file_pattern, j.include_subfolders, $8, $9, $10
            from job j left join execution e on e.job_id = j.id where j.id = $0
            """,
            job.Id, connection.Id, connection.Name, connection.Server, connection.Login, connection.TrustServerCertificate,
            job.Database, job.Folder, settings.Threads, settings.StopOnFailure, settings.ValidateBeforeRunning);
        var number = (long)Command(db, "select number from execution where id = $0", id).ExecuteScalar()!;
        Command(db, $"update job set activity = {NextActivity} where id = $0", job.Id).ExecuteNonQuery();
        for (var i = 0; i < paths.Count; i++)
            Command(db, "insert into script (execution_id, ordinal, path) values ($0, $1, $2)", id, i, paths[i]).ExecuteNonQuery();
        Command(db, """
            insert into pass (execution_id, number, kind, started_at, os_user, server_login, server_name, database_name)
            values ($0, $1, $2, $3, $4, $5, $6, $7)
            """,
            id, pass.Number, pass.Kind.ToString(), pass.StartedAt.ToString("O"), pass.OsUser, pass.ServerLogin, pass.ServerName, pass.DatabaseName)
            .ExecuteNonQuery();
        for (var i = 0; i < paths.Count; i++)
            Command(db, "insert into attempt (execution_id, ordinal, pass, status) values ($0, $1, $2, $3)",
                id, i, pass.Number, nameof(ScriptStatus.Queued)).ExecuteNonQuery();
        tx.Commit();
        return new Execution(id, job.Id, (int)number, connection.Name, connection.Server, job.Database,
            paths.Select(path => new Script(path, ScriptStatus.Queued, Pass: pass.Number)).ToList(), [pass], settings, null,
            job.FilePattern, job.IncludeSubfolders);
    }

    /// <summary>
    /// Adds the next Pass of the Execution with a Queued Attempt for each Script at the given ordinals. The Execution is in progress
    /// again until <see cref="FinishPass"/>.
    /// </summary>
    public void AddPass(long executionId, Pass pass, IEnumerable<int> ordinals)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Command(db, """
            insert into pass (execution_id, number, kind, started_at, os_user, server_login, server_name, database_name)
            values ($0, $1, $2, $3, $4, $5, $6, $7)
            """,
            executionId, pass.Number, pass.Kind.ToString(), pass.StartedAt.ToString("O"), pass.OsUser, pass.ServerLogin, pass.ServerName,
            pass.DatabaseName).ExecuteNonQuery();
        foreach (var ordinal in ordinals)
            Command(db, "insert into attempt (execution_id, ordinal, pass, status) values ($0, $1, $2, $3)",
                executionId, ordinal, pass.Number, nameof(ScriptStatus.Queued)).ExecuteNonQuery();
        Command(db, "update execution set result = null where id = $0", executionId).ExecuteNonQuery();
        Command(db, $"update job set activity = {NextActivity} where id = (select job_id from execution where id = $0)", executionId)
            .ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// The Connection, folder and file pattern that the Execution recorded when it started. The Connection's default database is the
    /// database.
    /// </summary>
    public (Connection Connection, string Folder, string FilePattern) Recorded(long executionId)
    {
        using var db = Open();
        using var reader = Command(db, """
            select connection_id, connection_name, server, login, database, trust_server_certificate, sign_in, folder, file_pattern
            from execution where id = $0
            """, executionId).ExecuteReader();
        reader.Read();
        return (new Connection(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
            reader.GetBoolean(5), Enum.Parse<SignIn>(reader.GetString(6))), reader.GetString(7), reader.GetString(8));
    }

    public Settings GlobalDefaults()
    {
        using var db = Open();
        using var reader = Command(db, "select threads, stop_on_failure, validate_before_running from settings").ExecuteReader();
        reader.Read();
        return new Settings(reader.GetInt32(0), reader.GetBoolean(1), reader.GetBoolean(2));
    }

    public Appearance Appearance()
    {
        using var db = Open();
        return Enum.Parse<Appearance>((string)Command(db, "select appearance from settings").ExecuteScalar()!);
    }

    public void SaveAppearance(Appearance appearance)
    {
        using var db = Open();
        Command(db, "update settings set appearance = $0", appearance.ToString()).ExecuteNonQuery();
    }

    public void SaveGlobalDefaults(Settings settings)
    {
        using var db = Open();
        Command(db, "update settings set threads = $0, stop_on_failure = $1, validate_before_running = $2",
            settings.Threads, settings.StopOnFailure, settings.ValidateBeforeRunning).ExecuteNonQuery();
    }

    /// <summary>Saves each Script's Attempt in the Pass that <see cref="Script.Pass"/> names, all in one transaction.</summary>
    public void UpdateScripts(long executionId, IEnumerable<(int Ordinal, Script Script)> scripts)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        foreach (var (ordinal, script) in scripts)
            Command(db, """
                update attempt set status = $3, error = $4, started_at = $5, duration_ticks = $6, messages = $7
                where execution_id = $0 and ordinal = $1 and pass = $2
                """,
                executionId, ordinal, script.Pass, script.Status.ToString(), script.Error, script.StartedAt?.ToString("O"), script.Duration?.Ticks,
                script.Messages)
                .ExecuteNonQuery();
        tx.Commit();
    }

    public void FinishPass(long executionId, int pass, ExecutionResult passResult, ExecutionResult executionResult)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Command(db, "update pass set result = $2 where execution_id = $0 and number = $1", executionId, pass, passResult.ToString()).ExecuteNonQuery();
        Command(db, "update execution set result = $1 where id = $0", executionId, executionResult.ToString()).ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>The Executions with a Pass that has not ended.</summary>
    public List<long> InProgressExecutionIds()
    {
        using var db = Open();
        using var reader = Command(db, "select distinct execution_id from pass where result is null order by execution_id").ExecuteReader();
        var ids = new List<long>();
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids;
    }

    public long? LastExecutionId(long jobId)
    {
        using var db = Open();
        return Command(db, "select max(id) from execution where job_id = $0", jobId).ExecuteScalar() as long?;
    }

    /// <summary>The ids of the Job's Executions, newest first.</summary>
    public List<long> ExecutionIds(long jobId)
    {
        using var db = Open();
        using var reader = Command(db, "select id from execution where job_id = $0 order by id desc", jobId).ExecuteReader();
        var ids = new List<long>();
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids;
    }

    /// <summary>
    /// The Execution with each Script's latest Attempt, its earlier Attempts, and every Pass. Without <paramref name="messages"/>, every
    /// Attempt's messages are empty.
    /// </summary>
    public Execution? GetExecution(long id, bool messages = true)
    {
        using var db = Open();
        Execution execution;
        using (var reader = Command(db, """
            select job_id, number, connection_name, server, database, result, threads, stop_on_failure, validate_before_running,
                file_pattern, include_subfolders
            from execution where id = $0
            """, id).ExecuteReader())
        {
            if (!reader.Read()) return null;
            execution = new Execution(id, reader.GetInt64(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                [], [], new Settings(reader.GetInt32(6), reader.GetBoolean(7), reader.GetBoolean(8)), Result(reader, 5),
                reader.GetString(9), reader.GetBoolean(10));
        }
        var passes = new List<Pass>();
        using (var reader = Command(db, """
            select number, kind, started_at, os_user, server_login, server_name, database_name, result
            from pass where execution_id = $0 order by number
            """, id).ExecuteReader())
        {
            while (reader.Read())
                passes.Add(new Pass(reader.GetInt32(0), Enum.Parse<PassKind>(reader.GetString(1)), Time(reader.GetString(2)), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), Result(reader, 7)));
        }
        // Rows come per Script, oldest Attempt first; only the latest Attempt brings its messages.
        var scripts = new List<Script>();
        var earlier = new List<Script>();
        using (var reader = Command(db, """
            select s.ordinal, s.path, a.status, a.error, a.started_at, a.duration_ticks, a.pass,
                case when $1 and a.pass = max(a.pass) over (partition by a.ordinal) then a.messages else '' end
            from script s join attempt a on a.execution_id = s.execution_id and a.ordinal = s.ordinal
            where s.execution_id = $0
            order by s.ordinal, a.pass
            """, id, messages).ExecuteReader())
        {
            while (reader.Read())
            {
                var again = scripts.Count > reader.GetInt32(0);
                if (again) earlier.Add(scripts[^1] with { EarlierAttempts = [] });
                else earlier = [];
                var attempt = new Script(reader.GetString(1), Enum.Parse<ScriptStatus>(reader.GetString(2)),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : Time(reader.GetString(4)),
                    reader.IsDBNull(5) ? null : TimeSpan.FromTicks(reader.GetInt64(5)),
                    reader.GetInt32(6), reader.GetString(7), [.. earlier]);
                if (again) scripts[^1] = attempt;
                else scripts.Add(attempt);
            }
        }
        return execution with { Scripts = scripts, Passes = passes };
    }

    // Three nullable columns from i on: threads, stop_on_failure, validate_before_running.
    private static Overrides ReadOverrides(SqliteDataReader reader, int i) => new(
        reader.IsDBNull(i) ? null : reader.GetInt32(i),
        reader.IsDBNull(i + 1) ? null : reader.GetBoolean(i + 1),
        reader.IsDBNull(i + 2) ? null : reader.GetBoolean(i + 2));

    private static ExecutionResult? Result(SqliteDataReader reader, int i) =>
        reader.IsDBNull(i) ? null : Enum.Parse<ExecutionResult>(reader.GetString(i));

    private SqliteConnection Open()
    {
        var db = new StoreConnection(connectionString);
        db.Open();
        return db;
    }

    /// <summary>
    /// Keeps its commands alive until it closes, so closing finalizes their statements and releases the file at once.
    /// A command collected earlier leaves its statements to the finalizer, and the file stays open until then.
    /// </summary>
    private sealed class StoreConnection(string connectionString) : SqliteConnection(connectionString)
    {
        private readonly List<SqliteCommand> commands = [];

        public override SqliteCommand CreateCommand()
        {
            var command = base.CreateCommand();
            commands.Add(command);
            return command;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var command in commands) command.Dispose();
            base.Dispose(disposing);
        }
    }

    private static long Insert(SqliteConnection db, string sql, params object?[] args)
    {
        Command(db, sql, args).ExecuteNonQuery();
        return (long)Command(db, "select last_insert_rowid()").ExecuteScalar()!;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params object?[] args)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < args.Length; i++)
            command.Parameters.AddWithValue($"${i}", args[i] ?? DBNull.Value);
        return command;
    }

    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
}
