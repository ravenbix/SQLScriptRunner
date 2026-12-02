using Avalonia.Controls;

namespace SqlScriptRunner.App;

public sealed partial class HistoryView : UserControl
{
    public HistoryView()
    {
        InitializeComponent();
        // A double-click on an Execution opens it, like Show Scripts.
        Executions.DoubleTapped += (_, _) =>
        {
            if (DataContext is JobItem job && job.OpenExecutionCommand.CanExecute(null)) job.OpenExecutionCommand.Execute(null);
        };
    }
}
