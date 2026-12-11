using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using SQLScriptRunner.ViewModels;

namespace SQLScriptRunner.Views;

public partial class PreRunView : UserControl
{
    public PreRunView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is PreRunViewModel summary)
            summary.PropertyChanged += MoveFocus;
    }

    // The prompt that has the focus goes away after the sign-in. Keep the focus in the dialog: Start Run (or the database name
    // field of Display warning before it is typed), or Retry after a failure.
    private void MoveFocus(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PreRunViewModel.IsSignedIn) or nameof(PreRunViewModel.CanRetry)))
            return;

        Dispatcher.UIThread.Post(() =>
        {
            // After Cancel or Start Run the dialog is closed, and the focus is back at the command that opened it.
            if (TopLevel.GetTopLevel(this) is null || DataContext is not PreRunViewModel summary)
                return;
            if (summary.IsSignedIn)
                (summary.StartCommand.CanExecute(null) ? (Control)PreRunStart : PreRunConfirm).Focus();
            else if (summary.CanRetry)
                PreRunSignInRetry.Focus();
        });
    }
}
