using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The Settings tab: the Global defaults with a save bar, Appearance (applies at once), and where the local data is.</summary>
public sealed partial class SettingsTab : SaveBarScreen<Settings>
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

    protected override Editor<Settings> SaveBarEditor => editor;

    [ObservableProperty] public partial decimal EditThreads { get; set; }
    [ObservableProperty] public partial bool EditStopOnFailure { get; set; }
    [ObservableProperty] public partial bool EditValidateBeforeRunning { get; set; }

    protected override string SaveAction => "Save the Global defaults. Every Job that does not override them uses them from its next Execution.";
    protected override string DiscardAction => "Return every Global default to its last saved value.";

    /// <summary>The threads setting's maximum for the threads boxes, whose maximum is a decimal.</summary>
    public static decimal MaxThreads { get; } = Setting.Threads.Maximum!.Value;

    public string OriginalText => $"Original defaults: {Summary(Settings.Original)}";

    internal static string Summary(Settings s) => string.Join(", ", Setting.All.Select(setting => setting switch
    {
        // shortcut: Threads is the only number setting; give Setting a unit when a second one comes.
        Setting<int> n => $"{n.Value(s)} {(n.Value(s) == 1 ? "thread" : "threads")}",
        Setting<bool> b => $"{b.Label.ToLowerInvariant()} {OnOff(b.Value(s))}",
        _ => throw new NotSupportedException(setting.Name),
    }));

    internal static string OnOff(bool value) => value ? "on" : "off";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName?.StartsWith("Edit", StringComparison.Ordinal) == true) ShowSaveState();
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
