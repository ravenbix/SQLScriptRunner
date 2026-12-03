using System.Collections.Concurrent;

namespace SqlScriptRunner.Core;

/// <summary>What a Pass or a Validation asks the user, and where a Pass reports its progress. The Core calls it from its threads.</summary>
public interface IPassPrompts
{
    /// <summary>
    /// Asks for the Connection's password. Asked only for a SQL login that has no remembered password. Returns null when the user
    /// cancels; then nothing runs.
    /// </summary>
    Task<string?> AskPassword(Connection connection);

    /// <summary>
    /// Shows the warning that another Job's Active pass has the same Target. Returns false to cancel the Pass; then nothing runs and
    /// nothing is recorded. Validate never asks it.
    /// </summary>
    Task<bool> ConfirmSameTarget(string warning);

    /// <summary>
    /// Gets each change of the Execution, in order, from when the Pass is recorded until it ends. Validate never reports. Does nothing
    /// unless implemented: <see cref="ActivePass.Progress"/> keeps the newest report.
    /// </summary>
    void Report(Execution execution) { }
}

/// <summary>
/// An Active pass, from Start, Resume or Rerun selected until it ends, including while it signs in. It claims its Job, so the Job has at
/// most one, and runs off the caller's thread. A stop before the Pass is recorded records nothing and runs nothing; after that, Cancel
/// and Force stop act on its Scripts.
/// </summary>
public sealed class ActivePass
{
    // Not disposed: they have no timer, and a stop can come at any moment.
    private readonly CancellationTokenSource stop = new(), forceStop = new();
    private readonly ConcurrentDictionary<string, MessageLog> runningMessages = new();
    private ExecutionLedger.PassRecord? record;
    private CancellationTokenRegistration cancelQueued;
    private Execution? progress, ended;

    internal ActivePass(IPassPrompts prompts, Func<ActivePass, Task<Execution?>> run)
    {
        Prompts = prompts;
        Reports = new Reporter(this);
        Completion = Task.Run(() => run(this));
    }

    /// <summary>The newest progress report: null until the Pass is recorded. It can come from any thread.</summary>
    public Execution? Progress => Volatile.Read(ref progress);

    /// <summary>The Execution as recorded now: null until the Pass is recorded; once the Pass ended, with its result.</summary>
    public Execution? Execution => Volatile.Read(ref ended) ?? Volatile.Read(ref record)?.Execution;

    /// <summary>
    /// Completes when the Pass has ended, with the ended Execution; or null when nothing ran: the user cancelled a prompt, or the Pass
    /// stopped before it was recorded. Fails with the errors that <see cref="ScriptRunner.Start"/> lists.
    /// </summary>
    public Task<Execution?> Completion { get; }

    /// <summary>
    /// Once <see cref="Completion"/> has completed: the Job's error (see <see cref="ScriptRunner.LastError"/>), else the message of the
    /// error that ended the Pass, else null.
    /// </summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Before the Pass is recorded, stops it: nothing is recorded and nothing runs. After that, cancels it like Stop on first failure: no new
    /// Script starts, running Scripts finish and queued Scripts become Cancelled. The caller asks the user to confirm first. Does nothing
    /// once the Pass has ended.
    /// </summary>
    public void Cancel() => stop.Cancel();

    /// <summary>
    /// Before the Pass is recorded, stops it like <see cref="Cancel"/>. After that, queued Scripts become Cancelled and every running
    /// command is cancelled on the server: each stopped Script rolls back its open transaction, closes its session and becomes Failed with
    /// <see cref="FailReason.ForceStopped"/>. The caller warns the user that running Scripts may be partly applied, and asks to confirm.
    /// Does nothing once the Pass has ended.
    /// </summary>
    public void ForceStop()
    {
        stop.Cancel();
        forceStop.Cancel();
    }

    /// <summary>
    /// The messages so far of the Script's running Attempt, or null when it is not running. A finished Attempt keeps its messages in
    /// <see cref="Script.Messages"/>.
    /// </summary>
    public string? Messages(string path) => runningMessages.TryGetValue(path, out var messages) ? messages.ToString() : null;

    internal IPassPrompts Prompts { get; }

    /// <summary>Keeps each report as <see cref="Progress"/> and sends it on to the prompts.</summary>
    internal IProgress<Execution> Reports { get; }

    /// <summary>The claimed Job; set once the Pass has claimed it.</summary>
    internal long JobId { get; private set; }

    /// <summary>Stops the Pass before it is recorded: see <see cref="Cancel"/>.</summary>
    internal CancellationToken Stopping => stop.Token;

    /// <summary>Stops the running Scripts: see <see cref="ForceStop"/>.</summary>
    internal CancellationToken ForceStopping => forceStop.Token;

    /// <summary>
    /// Claims the Job for this Pass until it ends, and keeps the error of a Pass that fails to start, ends with a failed Script or stops on
    /// an unexpected error on the Job: see <see cref="ScriptRunner.LastError"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Job already has an Active pass; nothing is kept as the Job's error.</exception>
    internal async Task<Execution?> ClaimAsync(long jobId, ConcurrentDictionary<long, (string Server, string Database)?> busyJobs,
        ExecutionLedger ledger, Func<Task<Execution?>> run)
    {
        // In this process only: one instance runs for each data folder. Not kept as the Job's error, which belongs to the running Pass.
        if (!busyJobs.TryAdd(jobId, null))
        {
            var busy = new InvalidOperationException("The Job has a Pass in progress.");
            Error = ledger.LastError(jobId) ?? busy.Message;
            throw busy;
        }
        JobId = jobId;
        Exception? failed = null;
        try
        {
            return await run();
        }
        catch (Exception ex)
        {
            failed = ex;
            ledger.KeepError(jobId, ex);
            throw;
        }
        finally
        {
            busyJobs.TryRemove(jobId, out _);
            Error = ledger.LastError(jobId) ?? failed?.Message;
        }
    }

    /// <summary>The Pass is recorded: from now on a stop cancels its queued Scripts. Returns the record.</summary>
    internal ExecutionLedger.PassRecord Recorded(ExecutionLedger.PassRecord recorded)
    {
        Volatile.Write(ref record, recorded);
        // Before the first report: a stop that came after the last check cancels every Script before one starts.
        cancelQueued = stop.Token.Register(recorded.CancelQueued);
        return recorded;
    }

    /// <summary>Ends the recorded Pass: see <see cref="ExecutionLedger.PassRecord.End"/>. A later stop changes nothing.</summary>
    internal Execution End(Exception? unexpected)
    {
        cancelQueued.Dispose();
        var execution = record!.End(unexpected);
        Volatile.Write(ref ended, execution);
        return execution;
    }

    /// <summary>Collects the messages of the Script's Attempt while it runs, until <see cref="Finished"/>.</summary>
    internal MessageLog Running(string path) => runningMessages[path] = new MessageLog();

    // After the Attempt saved its messages, so a reader always finds them in one place or the other.
    internal void Finished(string path) => runningMessages.TryRemove(path, out _);

    private sealed class Reporter(ActivePass pass) : IProgress<Execution>
    {
        public void Report(Execution value)
        {
            Volatile.Write(ref pass.progress, value);
            pass.Prompts.Report(value);
        }
    }
}

/// <summary>The messages of one Attempt, one per line: at most 1 MB (UTF-8), then one truncation line. Lines can come from any thread.</summary>
internal sealed class MessageLog
{
    private const int Limit = 1024 * 1024;
    private readonly System.Text.StringBuilder text = new();
    private int bytes;
    private bool truncated;

    public void Add(string line)
    {
        lock (text)
        {
            if (truncated) return;
            bytes += System.Text.Encoding.UTF8.GetByteCount(line) + 1;
            truncated = bytes > Limit;
            text.Append(truncated ? "…output truncated" : line).Append('\n');
        }
    }

    public override string ToString()
    {
        lock (text) return text.ToString();
    }
}
