using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

// The Validate tab (US-10): the Connection, the files and the syntax, with saved values. Available at any time, also during a Pass.
public sealed partial class JobItem
{
    /// <summary>The latest Validation of this Job in this session, from Validate or from Validate before running; else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidation), nameof(ValidationSummary), nameof(VisibleValidationScripts), nameof(ValidationAllText),
        nameof(ValidText), nameof(InvalidText))]
    public partial Validation? Validation { get; private set; }

    /// <summary>Every Script of the Validation, in run order.</summary>
    public IReadOnlyList<ValidationItem> ValidationScripts { get; private set; } = [];

    /// <summary>True from Validate until it ends, including while the password is asked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidateTip), nameof(ValidationSummary))]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    public partial bool Validating { get; private set; }

    /// <summary>Why the last Validate checked no Script, for example a failed connection; else null.</summary>
    [ObservableProperty] public partial string? ValidationError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleValidationScripts), nameof(FilterValidationAll), nameof(FilterValid), nameof(FilterInvalid))]
    public partial string ValidationFilter { get; set; } = "All";

    public bool HasValidation => Validation is not null;

    public string ValidationSummary => Validating ? "Validating…"
        : Validation is { } v ? $"Validated at {v.ValidatedAt.ToLocalTime():HH:mm:ss}, with saved values: {v.Valid} Valid, {v.Invalid} Invalid"
        : "";

    public IEnumerable<ValidationItem> VisibleValidationScripts =>
        ValidationFilter == "All" ? ValidationScripts : ValidationScripts.Where(s => s.Status == ValidationFilter).ToList();

    public bool FilterValidationAll => ValidationFilter == "All";
    public bool FilterValid => ValidationFilter == ValidationItem.Valid;
    public bool FilterInvalid => ValidationFilter == ValidationItem.Invalid;

    public string ValidationAllText => $"All {ValidationScripts.Count}";
    public string ValidText => $"Valid {Validation?.Valid ?? 0}";
    public string InvalidText => $"Invalid {Validation?.Invalid ?? 0}";

    [RelayCommand]
    private void ShowValidation(string filter) => ValidationFilter = filter;

    private bool CanValidate() => !Validating && SetupUnavailable is null;

    public string ValidateTip => Validating ? "Unavailable: a Validation is in progress."
        : SetupUnavailable ?? "Check the Connection, the files and the syntax of each batch with the saved values. It changes nothing in the database.";

    /// <summary>Asks about unsaved changes first, then validates with the saved values.</summary>
    [RelayCommand(CanExecute = nameof(CanValidate))]
    private async Task Validate()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanValidate()) return;
        Validating = true;
        ValidationError = null;
        try
        {
            // The core's file and database work runs off the UI thread; the Sign in dialog comes back to it.
            var id = Job.Id;
            if (await Task.Run(() => owner.Runner.ValidateAsync(id, connection => Dispatcher.UIThread.InvokeAsync(() => owner.AskPassword(connection))))
                is { } validation)
                Show(validation);
        }
        catch (Exception ex) when (ex is TargetConnectionException or InvalidOperationException or IOException)
        {
            ValidationError = ex is TargetConnectionException ? $"Nothing was checked: the connection failed. {ex.Message}" : $"Nothing was checked. {ex.Message}";
        }
        finally
        {
            Validating = false;
        }
    }

    private void Show(Validation validation)
    {
        ValidationScripts = validation.Scripts.Select((s, i) => new ValidationItem(i + 1, s)).ToList();
        ValidationFilter = "All";
        Validation = validation;
    }
}

/// <summary>A Script of a Validation: Valid, or Invalid with the reason and where it happened.</summary>
public sealed class ValidationItem(int number, ScriptValidation script)
{
    public const string Valid = nameof(Valid), Invalid = nameof(Invalid);

    public int Number { get; } = number;

    /// <summary>Stored with /, shown with the platform separator.</summary>
    public string Path { get; } = script.Path.Replace('/', System.IO.Path.DirectorySeparatorChar);

    /// <summary>Valid or Invalid. The pill styles use it as their tag.</summary>
    public string Status => script.IsValid ? Valid : Invalid;

    public string? Error => script.Error;
    public bool HasError => script.Error is not null;
}
