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
        {
            summary.PropertyChanged += MoveFocus;
            if (summary.Prompt is { } prompt)
                prompt.PropertyChanged += MoveFocus;
        }
    }

    // The control that has the focus goes away at each step of the sign-in. Keep the focus in the dialog:
    // the field, Retry after a failure, or Start Run after the sign-in.
    private void MoveFocus(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PasswordPromptViewModel.Error) or nameof(PasswordPromptViewModel.IsConnecting)
            or nameof(PreRunViewModel.IsSignedIn) or nameof(PreRunViewModel.SignInError)))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            // After Cancel or Start Run the dialog is closed, and the focus is back at the command that opened it.
            if (TopLevel.GetTopLevel(this) is null || DataContext is not PreRunViewModel summary)
                return;
            if (summary.IsSignedIn)
                PreRunStart.Focus();
            else if (summary.SignInError is not null)
                PreRunSignInRetry.Focus();
            else if (summary.Prompt is { IsConnecting: false } prompt)
                (prompt.HasError ? (Control)PreRunRetry : PreRunPassword).Focus();
        });
    }
}
