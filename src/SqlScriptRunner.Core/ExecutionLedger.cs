namespace SqlScriptRunner.Core;

/// <summary>
/// The record of each Execution: every change to Script state, the end of each Pass with its result and the Execution's result, and the
/// Job's error. Nothing else writes these to the <see cref="Store"/>.
/// </summary>
internal sealed class ExecutionLedger(Store store, TimeProvider time)
{
    private readonly Store store = store;
    private readonly TimeProvider time = time;

    /// <summary>
    /// Records the Job's next Execution with its first Pass, every Script Queued. The Execution records the Connection, the Job's fields
    /// and the settings in effect.
    /// </summary>
    public PassRecord Begin(Job job, Connection connection, IReadOnlyList<string> paths, Settings settings, Pass pass,
        IProgress<Execution>? progress) =>
        new(this, store.AddExecution(job, connection, paths, settings, pass), progress);

    /// <summary>
    /// Records the Execution's next Pass, numbered after its last one, with a new Queued Attempt for each Script at
    /// <paramref name="ordinals"/>. The Execution is in progress again until the Pass ends.
    /// </summary>
    public PassRecord Begin(Execution execution, IReadOnlyCollection<int> ordinals, Pass pass, IProgress<Execution>? progress)
    {
        pass = pass with { Number = execution.Passes.Count + 1 };
        store.AddPass(execution.Id, pass, ordinals);
        var scripts = execution.Scripts.ToArray();
        foreach (var i in ordinals)
            scripts[i] = new Script(scripts[i].Path, ScriptStatus.Queued, Pass: pass.Number,
                EarlierAttempts: [.. scripts[i].EarlierAttempts, scripts[i] with { EarlierAttempts = [], Messages = "" }]);
        return new(this, execution with { Scripts = scripts, Passes = [.. execution.Passes, pass], Result = null }, progress);
    }

    /// <summary>
    /// Crash recovery: ends every Pass that the app left in progress, as <see cref="PassRecord.EndInterrupted"/> does. Returns the warning
    /// for the user, or null when no Pass was in progress.
    /// </summary>
    public string? EndInterrupted()
    {
        var lines = new List<string>();
        var (interrupted, cancelledTotal) = (0, 0);
        foreach (var id in store.InProgressExecutionIds())
        {
            var record = new PassRecord(this, store.GetExecution(id)!, null);
            var (failed, cancelled) = (record.Execution.Count(ScriptStatus.Running), record.Execution.Count(ScriptStatus.Queued));
            var ended = record.EndInterrupted();
            (interrupted, cancelledTotal) = (interrupted + failed, cancelledTotal + cancelled);
            lines.Add($"In {store.Jobs(ended.JobId).Single().Name} on {ended.LatestPass.ServerName}, " +
                $"{ScriptsWere(failed)} marked Failed (Interrupted) and " +
                $"{ScriptsWere(cancelled)} marked Cancelled.");
        }
        if (lines.Count == 0) return null;
        // What happened to the Scripts comes first: the banner shows one line.
        var first = interrupted > 0
            ? $"{ScriptsWere(interrupted)} interrupted and may be partly applied."
            : $"{ScriptsWere(cancelledTotal)} marked Cancelled.";
        return string.Join(" ", [first, "SQL Script Runner closed unexpectedly last time.", .. lines]);
    }

    /// <summary>
    /// Keeps the error of a Pass that failed to start or stopped on an unexpected error on its Job, until it is dismissed. Once the Pass is
    /// recorded, Scripts may have run, so every error is unexpected.
    /// </summary>
    public void KeepError(long jobId, Exception ex, bool recorded) => store.SetLastError(jobId, ex switch
    {
        _ when recorded => $"The Pass stopped on an unexpected error. {ex.Message}",
        TargetConnectionException => $"Nothing ran: the connection failed. {ex.Message}",
        InvalidOperationException or IOException => $"Nothing ran. {ex.Message}",
        _ => $"The Pass stopped on an unexpected error. {ex.Message}",
    });

    public void DismissError(long jobId) => store.SetLastError(jobId, null);

    /// <summary>The Job's kept error, or null.</summary>
    public string? LastError(long jobId) => store.LastError(jobId);

    private static string Scripts(int count) => $"{count} Script{(count == 1 ? "" : "s")}";

    /// <summary>"1 Script was" or "2 Scripts were".</summary>
    private static string ScriptsWere(int count) => $"{Scripts(count)} {(count == 1 ? "was" : "were")}";

    /// <summary>
    /// The result of an Execution or a Pass, from each Script's latest Attempt: Failed if any Script failed for a reason other than a
    /// force stop, else Cancelled if any Script is Cancelled or was force stopped, else Succeeded.
    /// </summary>
    private static ExecutionResult Result(IEnumerable<Script> scripts)
    {
        var list = scripts.ToList();
        return list.Any(s => s is { Status: ScriptStatus.Failed, Reason: not FailReason.ForceStopped }) ? ExecutionResult.Failed
            : list.Any(s => s.Status == ScriptStatus.Cancelled || s.Reason == FailReason.ForceStopped) ? ExecutionResult.Cancelled
            : ExecutionResult.Succeeded;
    }

    /// <summary>
    /// One recorded Pass until it ends. Each change is saved at once, in one transaction, and reported to the progress from any thread;
    /// changes are serialized, so reports and saved rows change together, in order.
    /// </summary>
    public sealed class PassRecord
    {
        private readonly ExecutionLedger ledger;
        private readonly Execution begun;
        private readonly Script[] scripts;
        private readonly IProgress<Execution>? progress;

        internal PassRecord(ExecutionLedger ledger, Execution begun, IProgress<Execution>? progress)
        {
            (this.ledger, this.begun, this.progress) = (ledger, begun, progress);
            scripts = begun.Scripts.ToArray();
        }

        /// <summary>The Execution as recorded now.</summary>
        public Execution Execution
        {
            get
            {
                lock (scripts) return begun with { Scripts = scripts.ToArray() };
            }
        }

        /// <summary>Marks the Queued Script Running from now. Returns false, changing nothing, when it is not Queued, for example Cancelled.</summary>
        public bool Start(int ordinal)
        {
            lock (scripts)
            {
                Change((i, s) => i == ordinal && s.Status == ScriptStatus.Queued
                    ? s with { Status = ScriptStatus.Running, StartedAt = ledger.time.GetUtcNow() } : s);
                return scripts[ordinal].Status == ScriptStatus.Running;
            }
        }

        /// <summary>
        /// Marks the running Script Succeeded, or Failed for the reason, with its duration until now and its messages. A failure with Stop
        /// on first failure also marks the Queued Scripts Cancelled.
        /// </summary>
        public void Finish(int ordinal, string messages, (FailReason Reason, string? Error)? failure)
        {
            var stop = failure is not null && begun.Settings.StopOnFailure;
            Change((i, s) => i == ordinal ? s with
            {
                Status = failure is null ? ScriptStatus.Succeeded : ScriptStatus.Failed,
                Error = failure is var (reason, error) ? Script.ErrorText(reason, error) : null,
                Reason = failure?.Reason,
                Duration = ledger.time.GetUtcNow() - s.StartedAt,
                Messages = messages,
            } : stop && s.Status == ScriptStatus.Queued ? s with { Status = ScriptStatus.Cancelled } : s);
        }

        private volatile bool cancelRequested;

        /// <summary>Marks the Queued Scripts Cancelled, so none of them starts, and marks the Pass cancelled.</summary>
        public void CancelQueued()
        {
            cancelRequested = true;
            Change((_, s) => s.Status == ScriptStatus.Queued ? s with { Status = ScriptStatus.Cancelled } : s);
        }

        /// <summary>
        /// Ends the Pass and saves its result and the Execution's. Returns the ended Execution. After an <paramref name="unexpected"/>
        /// error, the Running Scripts fail with it and the Queued ones are Cancelled, without a report: the report can be what failed. The
        /// caller then keeps the error with <see cref="KeepError"/>. Else, when a Script of the Pass failed for a reason other than a force
        /// stop, the Job keeps the Pass's error. When the Execution ends Succeeded and the Pass was not
        /// cancelled, the Job's error is cleared.
        /// </summary>
        public Execution End(Exception? unexpected = null)
        {
            var ended = Close(unexpected is null ? null : (FailReason.Error, unexpected.Message));
            if (unexpected is null) KeepPassError(ended);
            if (ended.Result == ExecutionResult.Succeeded && !cancelRequested) ledger.store.SetLastError(ended.JobId, null);
            return ended;
        }

        /// <summary>
        /// Ends a Pass that the app left in progress when it closed unexpectedly: its Running Scripts become Failed with
        /// <see cref="FailReason.Interrupted"/> and its Queued Scripts become Cancelled, so Resume reruns them. The Job keeps an error
        /// also when no Script failed (US-7).
        /// </summary>
        public Execution EndInterrupted()
        {
            var cancelled = Execution.Count(ScriptStatus.Queued);
            var ended = Close((FailReason.Interrupted, null));
            if (!KeepPassError(ended) && cancelled > 0)
                ledger.store.SetLastError(ended.JobId, $"Pass {ended.LatestPass.Number} of Execution {ended.Number} was interrupted: " +
                    $"{ScriptsWere(cancelled)} marked Cancelled.");
            return ended;
        }

        /// <summary>
        /// Ends the Pass: the Running Scripts fail for <paramref name="unfinished"/>, if given, and the Queued ones are Cancelled; then the
        /// results are saved, also when that change fails.
        /// </summary>
        private Execution Close((FailReason Reason, string? Error)? unfinished)
        {
            lock (scripts)
            {
                var pass = begun.LatestPass;
                ExecutionResult passResult, result;
                try
                {
                    if (unfinished is var (reason, error))
                        Change((_, s) => s.Status switch
                        {
                            ScriptStatus.Queued => s with { Status = ScriptStatus.Cancelled },
                            ScriptStatus.Running => s with { Status = ScriptStatus.Failed, Reason = reason, Error = Script.ErrorText(reason, error) },
                            _ => s,
                        }, report: false);
                }
                finally
                {
                    (passResult, result) = (Result(scripts.Where(s => s.Pass == pass.Number)), Result(scripts));
                    ledger.store.FinishPass(begun.Id, pass.Number, passResult, result);
                }
                return Execution with { Passes = [.. begun.Passes.SkipLast(1), pass with { Result = passResult }], Result = result };
            }
        }

        /// <summary>Keeps the Pass's error on its Job when a Script of the Pass failed, except by a force stop. Returns whether one did.</summary>
        private bool KeepPassError(Execution ended)
        {
            if (ended.LatestPassScripts.Where(s => s is { Status: ScriptStatus.Failed, Reason: not FailReason.ForceStopped }).ToList()
                is not [var first, ..] failed) return false;
            ledger.store.SetLastError(ended.JobId, $"Pass {ended.LatestPass.Number} of Execution {ended.Number} failed: " +
                $"{Scripts(failed.Count)} failed. First: {first.Path}");
            return true;
        }

        /// <summary>Changes the Scripts, saves the changed ones in one transaction and reports the Execution.</summary>
        private void Change(Func<int, Script, Script> change, bool report = true)
        {
            lock (scripts)
            {
                var changed = scripts.Select((s, i) => (Ordinal: i, Script: change(i, s))).Where(c => c.Script != scripts[c.Ordinal]).ToList();
                // Saved first: a failed save leaves memory as the database has it, so the end of the Pass still fails a Running Script.
                ledger.store.UpdateScripts(begun.Id, changed);
                foreach (var (i, script) in changed) scripts[i] = script;
                if (report) progress?.Report(Execution);
            }
        }
    }
}
