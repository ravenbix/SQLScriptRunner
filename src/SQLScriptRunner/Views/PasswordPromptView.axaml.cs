using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SQLScriptRunner.ViewModels;

namespace SQLScriptRunner.Views;

public partial class PasswordPromptView : UserControl
{
    public PasswordPromptView()
    {
        InitializeComponent();
    }

    // The inline prompt of the Validate panel comes into a dialog that is open: the dialog host moves no focus then.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => PromptPassword.Focus());
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is PasswordPromptViewModel prompt)
            prompt.PropertyChanged += MoveFocus;
    }

    // The control that has the focus goes away at each step. Keep the focus in the dialog: the field, or Retry after a failure.
    private void MoveFocus(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PasswordPromptViewModel.Error) or nameof(PasswordPromptViewModel.IsConnecting)
            && sender is PasswordPromptViewModel { IsConnecting: false } prompt)
        {
            Dispatcher.UIThread.Post(() =>
            {
                // After the last connect the dialog is closed, and the focus is back at the command that opened it.
                if (TopLevel.GetTopLevel(this) is not null)
                    (prompt.HasError ? (Control)PromptRetry : PromptPassword).Focus();
            });
        }
    }
}
