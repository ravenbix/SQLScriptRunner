using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary><paramref name="Error"/> is the message of the last failure. Not done and no error: the user cancelled before a connect.</summary>
public record SignInResult(bool Done, string? Error);

/// <summary>The sign-in prompts of a Connection. Each connect of the UI goes through <see cref="RunAsync"/>.</summary>
public static class SignInPrompt
{
    /// <summary>
    /// Does <paramref name="work"/> with the sign-in of the Connection, off the UI thread. SQL Server login: the prompt
    /// asks for the password first, and shows a failure with Retry and Cancel. The other modes have no prompt.
    /// </summary>
    public static Task<SignInResult> RunAsync(MainViewModel main, Connection connection, Func<string?, Task> work) =>
        RunAsync(connection, work, prompt => main.Dialog = prompt, prompt =>
        {
            if (main.Dialog == prompt)
                main.Dialog = null;
        });

    /// <summary>The same sign-in for a prompt that is not a dialog of its own: the caller shows and hides the prompt.</summary>
    public static async Task<SignInResult> RunAsync(
        Connection connection, Func<string?, Task> work, Action<PasswordPromptViewModel> show, Action<PasswordPromptViewModel> hide)
    {
        if (connection.AuthMode != AuthMode.Sql)
        {
            try
            {
                await Task.Run(() => work(null));
                return new(true, null);
            }
            catch (Exception e)
            {
                return new(false, e.Message);
            }
        }

        var prompt = new PasswordPromptViewModel(connection.Login ?? "", work);
        show(prompt);
        var result = await prompt.Result;
        hide(prompt);
        return result;
    }
}

/// <summary>The password prompt of a SQL Server login. The password stays in the prompt only until the connect starts.</summary>
public partial class PasswordPromptViewModel(string login, Func<string?, Task> work) : ViewModelBase
{
    private readonly TaskCompletionSource<SignInResult> _result = new();

    public string Title { get; } = $"Password for {login}";

    public Task<SignInResult> Result => _result.Task;

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    /// <summary>The message of the failed connect. Null shows the password field.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(CancelCommand))]
    public partial bool IsConnecting { get; private set; }

    public bool HasError => Error is not null;

    public bool CanEdit => !IsConnecting;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ConnectAsync()
    {
        var password = Password;
        Password = "";
        IsConnecting = true;
        try
        {
            await Task.Run(() => work(password));
            _result.TrySetResult(new(true, null));
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    private void Retry() => Error = null;

    // Not available during the connect, so Escape does nothing then. The connect ends at the connect timeout at the latest.
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Cancel() => _result.TrySetResult(new(false, Error));
}
