using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The Settings tab: the Global defaults with a save bar, Appearance (applies at once), and where the local data is.</summary>
public sealed partial class SettingsTab : ObservableObject
{
    private readonly MainViewModel owner;
    private readonly Editor<Settings> editor;

    public SettingsTab(MainViewModel owner)
    {
        this.owner = owner;
        editor = new(Draft, SaveDraft, Show);
        editor.Load(owner.GlobalDefaults);
        appearance = (int)owner.Runner.Appearance();
    }

    public IEditor Editor => editor;

    [ObservableProperty] public partial decimal EditThreads { get; set; }
    [ObservableProperty] public partial bool EditStopOnFailure { get; set; }
    [ObservableProperty] public partial bool EditValidateBeforeRunning { get; set; }

    public bool IsDirty => editor.HasChanges;
    public string SaveStateText => editor.Status;
    public string SaveTip => IsDirty ? "Save the Global defaults. Every Job that does not override them uses them from its next Execution." : "Unavailable: there are no unsaved changes.";
    public string DiscardTip => IsDirty ? "Return every Global default to its last saved value." : "Unavailable: there are no unsaved changes.";

    public string OriginalText => $"Original defaults: {Summary(Settings.Original)}";

    internal static string Summary(Settings s) =>
        $"{s.Threads} {(s.Threads == 1 ? "thread" : "threads")}, stop on first failure {OnOff(s.StopOnFailure)}, " +
        $"validate before running {OnOff(s.ValidateBeforeRunning)}";

    internal static string OnOff(bool value) => value ? "on" : "off";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName?.StartsWith("Edit", StringComparison.Ordinal) == true) ShowSaveState();
    }

    private void ShowSaveState()
    {
        foreach (var name in new[] { nameof(IsDirty), nameof(SaveStateText), nameof(SaveTip), nameof(DiscardTip) }) OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
    }

    private Settings Draft() => new((int)EditThreads, EditStopOnFailure, EditValidateBeforeRunning);

    private Settings? SaveDraft(Settings draft)
    {
        owner.Runner.SaveGlobalDefaults(draft);
        owner.GlobalDefaultsSaved(draft);
        return draft;
    }

    private void Show(Settings? settings)
    {
        if (settings is not null) (EditThreads, EditStopOnFailure, EditValidateBeforeRunning) = (settings.Threads, settings.StopOnFailure, settings.ValidateBeforeRunning);
    }

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Save()
    {
        editor.Save();
        ShowSaveState();
    }

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Discard() => editor.Discard();

    /// <summary>Sets the original values as unsaved changes; Save keeps them.</summary>
    [RelayCommand]
    private void Restore() => Show(Settings.Original);

    /// <summary>0 Use the system setting, 1 Light, 2 Dark. Applies and is saved at once, outside Save, because it changes no Job.</summary>
    public int AppearanceIndex
    {
        get => appearance;
        set
        {
            if (!SetProperty(ref appearance, value) || value < 0) return; // -1 while the box has no selection
            owner.Runner.SaveAppearance((Appearance)value);
            owner.ApplyAppearance((Appearance)value);
        }
    }

    private int appearance;

    public string DatabaseFile => owner.Runner.DatabaseFile;

    [RelayCommand]
    private Task ShowInFolder() => owner.ShowFolder(Path.GetDirectoryName(DatabaseFile)!);
}
