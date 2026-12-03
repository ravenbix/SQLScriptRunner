using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

// The Validate tab (US-10): the Connection, the files and the syntax, with saved values. Available at any time, also during a Pass.
public sealed partial class JobItem
{
    /// <summary>The latest Validation of this Job in this session, from Validate or from Validate before running; else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidation), nameof(ValidationSummary))]
    public partial Validation? Validation { get; private set; }

    /// <summary>The filters over every Script of the Validation, in run order.</summary>
    public FilterBar<ValidationItem, ValidationFilter> ValidationBar { get; } = new((script, filter) => filter switch
        {
            ValidationFilter.New => script.IsNew,
            ValidationFilter.Valid => script.Status == ValidationItem.Valid,
            _ => script.Status == ValidationItem.Invalid,
        },
        (ValidationFilter.All, "Show every Script in run order"),
        (ValidationFilter.Valid, "Show only Valid Scripts"),
        (ValidationFilter.Invalid, "Show only Invalid Scripts"),
        (ValidationFilter.New, "Show the Scripts that were not in the script list of the most recent Execution"));

    /// <summary>True from Validate until it ends, including while the password is asked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidateTip), nameof(ValidationSummary))]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    public partial bool Validating { get; private set; }

    /// <summary>Why the last Validate checked no Script, for example a failed connection; else null.</summary>
    [ObservableProperty] public partial string? ValidationError { get; private set; }

    public bool HasValidation => Validation is not null;

    public string ValidationSummary => Validating ? "Validating…"
        : Validation is { } v ? $"Validated at {v.ValidatedAt.ToLocalTime():HH:mm:ss}, with saved values: {v.Valid} Valid, {v.Invalid} Invalid"
        : "";

    /// <summary>How the saved pattern and Include subfolders differ from what the most recent Execution used. Validate uses the saved Job.</summary>
    public IReadOnlyList<string> ValidatePatternNotices => ScriptRunner.PatternNotices(Job, current);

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
        var stop = validateStop = new CancellationTokenSource();
        try
        {
            // The core's file and database work runs off the UI thread; the Sign in dialog comes back to it.
            var id = Job.Id;
            if (await Task.Run(() => owner.Runner.ValidateAsync(id, this, stop.Token)) is { } validation)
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

    // Stops the Validation in progress when the app closes. Not disposed: it has no timer.
    private CancellationTokenSource? validateStop;

    private void Show(Validation validation)
    {
        ValidationBar.Value = ValidationFilter.All;
        ValidationBar.Items = Items(validation);
        Validation = validation;
    }

    private List<ValidationItem> Items(Validation validation)
    {
        var news = ScriptRunner.NewScripts(validation.Scripts.Select(s => s.Path), current);
        return validation.Scripts.Select((s, i) => new ValidationItem(i + 1, s, news.Contains(s.Path))).ToList();
    }

    /// <summary>
    /// The most recent Execution changed: a new one started, so the marks clear, or one was deleted. Marks the Setup list and the
    /// Validation again. A Validation that failed before a Pass records nothing, so its marks stay.
    /// </summary>
    private void ShowNewMarks()
    {
        // Marks the listed files again without reading the folder: this runs on the UI thread as a Pass starts.
        var notInLast = ScriptRunner.NewScripts(SetupFiles.Select(f => f.RelativePath), current);
        foreach (var file in SetupFiles) file.NotInLast = notInLast.Contains(file.RelativePath);
        SetupBar.Refresh();
        OnPropertyChanged(nameof(SetupPatternNotices));
        if (Validation is { } validation) ValidationBar.Items = Items(validation);
        OnPropertyChanged(nameof(ValidatePatternNotices));
    }
}

/// <summary>A Script of a Validation: Valid, or Invalid with the reason and where it happened.</summary>
/// <param name="isNew">The Script is not in the most recent Execution's script list (US-2).</param>
public sealed class ValidationItem(int number, ScriptValidation script, bool isNew = false)
{
    public const string Valid = nameof(Valid), Invalid = nameof(Invalid);

    public int Number { get; } = number;

    /// <summary>Stored with /, shown with the platform separator.</summary>
    public string Path { get; } = script.Path.Replace('/', System.IO.Path.DirectorySeparatorChar);

    /// <summary>Valid or Invalid. The pill styles use it as their tag.</summary>
    public string Status => script.IsValid ? Valid : Invalid;

    public string? Error => script.Error;
    public bool HasError => script.Error is not null;

    public bool IsNew { get; } = isNew;
}
