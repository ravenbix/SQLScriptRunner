using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests.Fakes;

// Watches each progress report through the Core's internal hook. A test that sets OnReport or CollectReports starts the Pass through
// Started, which the password prompt waits for.
public sealed partial class FakePassPrompts
{
    /// <summary>Runs on each report, after it is collected, on the Pass's thread.</summary>
    public Action<Execution>? OnReport
    {
        get;
        init => (field, watching) = (value, true);
    }

    /// <summary>Collects the reports in <see cref="Reports"/>; also on when <see cref="OnReport"/> is set.</summary>
    public bool CollectReports
    {
        get => watching;
        init => watching = value;
    }

    /// <summary>Every report, in order. Reports come from several threads: lock it to read it while the Pass runs.</summary>
    public List<Execution> Reports { get; } = [];

    partial void Watch(ActivePass started)
    {
        if (watching) started.Reported = Report;
    }

    private void Report(Execution execution)
    {
        lock (Reports) Reports.Add(execution);
        OnReport?.Invoke(execution);
    }
}
