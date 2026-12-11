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
    /// A password that the user saved in the keystore connects with no prompt.
    /// </summary>
    public static Task<SignInResult> RunAsync(MainViewModel main, Connection connection, Func<string?, Task> work) =>
        RunAsync(main, connection, work, prompt => main.Dialog = prompt, prompt =>
        {
            if (main.Dialog == prompt)
                main.Dialog = null;
            if (prompt.SaveError is { } error)
                main.Dialog = new MessageDialog("The password was not saved", error, [main.Button("Close", isCancel: true)]);
        });

    /// <summary>
    /// The same sign-in for a prompt that is not a dialog of its own: the caller shows and hides the prompt, and shows its
    /// <see cref="PasswordPromptViewModel.SaveError"/>.
    /// </summary>
    public static async Task<SignInResult> RunAsync(
        MainViewModel main, Connection connection, Func<string?, Task> work, Action<PasswordPromptViewModel> show,
        Action<PasswordPromptViewModel> hide)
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

        // The key needs a saved Connection. The Workspace calls are on the UI thread (see ConnectionsViewModel).
        var workspace = connection.Id == 0 ? null : main.Workspace;
        var key = workspace?.KeystoreKey(connection.Id);
        var prompt = new PasswordPromptViewModel(connection.Login ?? "", work, main.Keystore, key is null ? null : async password =>
        {
            await main.Keystore.SaveAsync(key, password);
            workspace!.SetUseKeystore(connection.Id, true);
        });
        if (key is not null && workspace!.UsesKeystore(connection.Id))
        {
            try
            {
                var password = await main.Keystore.ReadAsync(key);
                try
                {
                    await Task.Run(() => work(password));
                    return new(true, null);
                }
                catch (Exception e)
                {
                    prompt.ShowFailedSavedPassword(e.Message);
                }
            }
            catch (Exception e)
            {
                // The saved entry stays.
                prompt.Notice = $"The saved password was not read. {e.Message} Type the password.";
            }
        }

        show(prompt);
        var result = await prompt.Result;
        hide(prompt);
        return result;
    }
}

/// <summary>The password prompt of a SQL Server login. The password stays in the prompt only until the connect starts.</summary>
/// <remarks>The check box is the only place where the user saves the password. A null <paramref name="save"/>: the Connection is not saved.</remarks>
public partial class PasswordPromptViewModel(
    string login, Func<string?, Task> work, IKeystore? keystore = null, Func<string, Task>? save = null) : ViewModelBase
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
    [NotifyPropertyChangedFor(nameof(CanEdit), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(CancelCommand))]
    public partial bool IsConnecting { get; private set; }

    public bool HasError => Error is not null;

    public bool CanEdit => !IsConnecting;

    /// <summary>The read of the saved password failed. Shows above the password field.</summary>
    public string? Notice { get; set; }

    /// <summary>Save the password in the keystore after a good connect.</summary>
    [ObservableProperty]
    public partial bool Save { get; set; }

    public string SaveLabel => $"Save the password in the {keystore?.Name ?? "keystore"}";

    public bool CanSave => SaveReason is null && CanEdit;

    /// <summary>Why the check box is disabled. Null: it is enabled.</summary>
    public string? SaveReason =>
        keystore is null || keystore.IsAvailable == false ? "No keystore on this machine"
        : save is null ? "Save the Connection first"
        : null;

    /// <summary>The connect was good and the save failed.</summary>
    public string? SaveError { get; private set; }

    /// <summary>The login with the saved password failed. A new password replaces the saved one, if the user does not clear the check box.</summary>
    public void ShowFailedSavedPassword(string error)
    {
        Error = error;
        Save = true;
    }

    // The first save in an app session checks that the machine has a keystore.
    partial void OnSaveChanged(bool value)
    {
        if (value)
            _ = CheckLaterAsync();
    }

    private async Task CheckLaterAsync()
    {
        await Task.Yield(); // the check box cannot take a new value while it sets this one
        await CheckKeystoreAsync();
    }

    private async Task<bool> CheckKeystoreAsync()
    {
        var available = keystore is not null && await keystore.CheckAsync();
        if (!available)
            Save = false;
        OnPropertyChanged(nameof(SaveReason));
        OnPropertyChanged(nameof(CanSave));
        return available;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ConnectAsync()
    {
        IsConnecting = true;
        try
        {
            // No keystore: the check box shows the reason, and the user connects again.
            if (Save && !await CheckKeystoreAsync())
                return;
            var password = Password;
            Password = "";
            await Task.Run(() => work(password));
            if (Save)
            {
                try
                {
                    await save!(password);
                }
                catch (Exception e)
                {
                    SaveError = e.Message;
                }
            }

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
