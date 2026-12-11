using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

// The Settings view: the Workspace settings (Save and Discard) and the Theme of this computer (immediate).
public partial class MainViewModel
{
    public IReadOnlyList<string> Themes { get; } = ["System", "Light", "Dark"];

    /// <summary>The Theme selection. Each change goes to the app state file immediately.</summary>
    public string Theme
    {
        get => Themes.Contains(State.Theme) ? State.Theme! : Themes[0];
        set
        {
            // A ComboBox gives null while it has no items.
            if (value is null || value == Theme)
                return;
            State.Theme = value;
            State.Save(_appStatePath);
            OnPropertyChanged();
        }
    }

    /// <summary>The result of the storage probe for the open Workspace file.</summary>
    [ObservableProperty]
    public partial string? StorageProbeText { get; private set; }

    // A second probe after the one of the storage warning: the probe reads OS signals only.
    partial void OnWorkspacePathChanged(string? value) => StorageProbeText = value is null ? null : _probe(value).Kind switch
    {
        StorageKind.Local => "On local storage",
        StorageKind.Network => "On network storage",
        StorageKind.Synced => "On synced storage",
        _ => "Storage type not known",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SettingsError))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand), nameof(DiscardSettingsCommand))]
    public partial string? DefaultParallelismText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SettingsError))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand), nameof(DiscardSettingsCommand))]
    public partial string? HistoryRunCountText { get; set; }

    /// <summary>The reason that Save is not available, or null when the two values are permitted.</summary>
    public string? SettingsError =>
        !IsWholeNumber(DefaultParallelismText, int.MaxValue, out _) ? "Default parallelism: enter a whole number, 1 or more."
        : !IsWholeNumber(HistoryRunCountText, 1000, out _) ? "Runs kept for each Job: enter a whole number from 1 to 1,000."
        : null;

    private bool SettingsChanged => Workspace is { } workspace
        && (DefaultParallelismText != Text(workspace.DefaultParallelism) || HistoryRunCountText != Text(workspace.HistoryRunCount));

    private bool CanSaveSettings => SettingsChanged && SettingsError is null;

    [RelayCommand(CanExecute = nameof(CanSaveSettings))]
    private void SaveSettings()
    {
        IsWholeNumber(DefaultParallelismText, int.MaxValue, out var defaultParallelism);
        IsWholeNumber(HistoryRunCountText, 1000, out var historyRunCount);
        try
        {
            InWorkspace(workspace => workspace.SaveSettings(defaultParallelism, historyRunCount));
        }
        catch (Exception e)
        {
            // The form keeps the values, so that the user can try again.
            Dialog = new MessageDialog("The settings were not saved", e.Message, [Button("Close", isCancel: true)]);
            return;
        }

        DiscardSettings();
    }

    /// <summary>Puts the stored values in the form.</summary>
    [RelayCommand(CanExecute = nameof(SettingsChanged))]
    private void DiscardSettings()
    {
        DefaultParallelismText = Workspace is null ? null : Text(Workspace.DefaultParallelism);
        HistoryRunCountText = Workspace is null ? null : Text(Workspace.HistoryRunCount);
        // The texts can be the same as before a Save, and then no property change tells the commands.
        SaveSettingsCommand.NotifyCanExecuteChanged();
        DiscardSettingsCommand.NotifyCanExecuteChanged();
    }

    partial void OnWorkspaceChanged(Workspace? value) => DiscardSettings();

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    // Digits only, with spaces permitted at the two ends.
    private static bool IsWholeNumber(string? text, int maximum, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out value)
        && value >= 1 && value <= maximum;
}
