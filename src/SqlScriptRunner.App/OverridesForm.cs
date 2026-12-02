using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>
/// The Overrides of a Connection or a Job on a form. Each setting shows the value in effect, where it comes from, and a link back to
/// the level below. <see cref="Value"/> changes when an Override changes.
/// </summary>
/// <param name="globalDefaults">The saved Global defaults.</param>
/// <param name="connection">The Connection's Overrides under a Job; <see cref="Overrides.None"/> on a Connection.</param>
/// <param name="level">"Job" or "Connection", for the tooltips.</param>
public sealed partial class OverridesForm : ObservableObject
{
    private readonly Func<Settings> globalDefaults;
    private readonly Func<Overrides> connection;

    public OverridesForm(Func<Settings> globalDefaults, Func<Overrides> connection, string level)
    {
        (this.globalDefaults, this.connection) = (globalDefaults, connection);
        Threads = new(() => Below.Threads, () => connection().Threads is not null, level, Changed);
        StopOnFailure = new(() => Below.StopOnFailure, () => connection().StopOnFailure is not null, level, Changed);
        ValidateBeforeRunning = new(() => Below.ValidateBeforeRunning, () => connection().ValidateBeforeRunning is not null, level, Changed);
    }

    public SettingRow<decimal> Threads { get; }
    public SettingRow<bool> StopOnFailure { get; }
    public SettingRow<bool> ValidateBeforeRunning { get; }

    // What applies without these Overrides.
    private Settings Below => connection().Over(globalDefaults());

    public Overrides Value
    {
        get => new((int?)Threads.Override, StopOnFailure.Override, ValidateBeforeRunning.Override);
        set => (Threads.Override, StopOnFailure.Override, ValidateBeforeRunning.Override) = (value.Threads, value.StopOnFailure, value.ValidateBeforeRunning);
    }

    /// <summary>The settings in effect, for example "6 threads, stop on first failure off, validate before running on".</summary>
    public string Summary => SettingsTab.Summary(Value.Over(Below));

    public bool HasOverrides => Value.Count > 0;

    public string OverrideCountText => Value.Count == 1 ? "1 override" : $"{Value.Count} overrides";

    public string RemoveAllTip => HasOverrides
        ? "Use the Connection's values or the Global defaults for every setting on this Job"
        : "Unavailable: this Job overrides no setting.";

    [RelayCommand]
    private void RemoveAll() => Value = Overrides.None;

    private void Changed()
    {
        foreach (var name in new[] { nameof(Value), nameof(Summary), nameof(HasOverrides), nameof(OverrideCountText), nameof(RemoveAllTip) }) OnPropertyChanged(name);
    }

    /// <summary>Shows the levels below again, after a Global default or the Connection changed.</summary>
    public void Refresh()
    {
        Threads.Refresh();
        StopOnFailure.Refresh();
        ValidateBeforeRunning.Refresh();
        Changed();
    }
}

/// <summary>One setting on an <see cref="OverridesForm"/>: the value in effect, its source, and the Override, null when there is none.</summary>
public sealed partial class SettingRow<T>(Func<T> below, Func<bool> fromConnection, string level, Action changed) : ObservableObject
    where T : struct
{
    /// <summary>Setting the value makes an Override, even when it equals the value below.</summary>
    public T Value
    {
        get => Override ?? below();
        set => Override = value;
    }

    public T? Override
    {
        get;
        set
        {
            if (EqualityComparer<T?>.Default.Equals(field, value)) return;
            field = value;
            Refresh();
            changed();
        }
    }

    public bool Overridden => Override is not null;

    public string Source => Overridden ? "Overridden" : fromConnection() ? "From connection" : "Global default";

    /// <summary>The link that removes the Override, with the value it goes back to: "Use connection (8)" or "Use global default (4)".</summary>
    public string FallbackText => $"{(fromConnection() ? "Use connection" : "Use global default")} ({Text(below())})";

    public string ResetTip => $"Remove the override on this {level}";

    public string SourceTip => $"Where the value comes from: this {level} (Overridden){(level == "Job" ? ", its Connection" : "")}, or the Global default";

    [RelayCommand]
    private void Reset() => Override = null;

    internal void Refresh() => OnPropertyChanged(string.Empty);

    private static string Text(T value) => value is bool on ? SettingsTab.OnOff(on) : $"{value}";
}
