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
/// <param name="level">Whose Overrides these are, for the tooltips.</param>
public sealed partial class OverridesForm : ObservableObject
{
    private readonly Func<Settings> globalDefaults;
    private readonly Func<Overrides> connection;

    public OverridesForm(Func<Settings> globalDefaults, Func<Overrides> connection, OverrideLevel level)
    {
        (this.globalDefaults, this.connection) = (globalDefaults, connection);
        Threads = new(() => Below(Setting.Threads), level, Changed);
        StopOnFailure = new(() => Below(Setting.StopOnFailure), level, Changed);
        ValidateBeforeRunning = new(() => Below(Setting.ValidateBeforeRunning), level, Changed);
    }

    public SettingRow<decimal> Threads { get; }
    public SettingRow<bool> StopOnFailure { get; }
    public SettingRow<bool> ValidateBeforeRunning { get; }

    // What applies without these Overrides, and where it comes from.
    private (T, OverrideLevel?) Below<T>(Setting<T> setting) where T : struct, IComparable<T> =>
        setting.Resolve(Overrides.None, connection(), globalDefaults());

    public Overrides Value
    {
        get => new((int?)Threads.Override, StopOnFailure.Override, ValidateBeforeRunning.Override);
        set => (Threads.Override, StopOnFailure.Override, ValidateBeforeRunning.Override) = (value.Threads, value.StopOnFailure, value.ValidateBeforeRunning);
    }

    /// <summary>The settings in effect, for example "6 threads, stop on first failure off, validate before running on".</summary>
    public string Summary => SettingsTab.Summary(Setting.ResolveAll(Value, connection(), globalDefaults()));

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
/// <param name="below">The value without this Override and where it comes from; null is the Global default.</param>
public sealed partial class SettingRow<T>(Func<(T Value, OverrideLevel? From)> below, OverrideLevel level, Action changed) : ObservableObject
    where T : struct
{
    /// <summary>Setting the value makes an Override, even when it equals the value below.</summary>
    public T Value
    {
        get => Override ?? below().Value;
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

    private bool FromConnection => below().From == OverrideLevel.Connection;

    public string Source => Overridden ? "Overridden" : FromConnection ? "From connection" : "Global default";

    /// <summary>The link that removes the Override, with the value it goes back to: "Use Connection (8)" or "Use Global default (4)".</summary>
    public string FallbackText => $"{(FromConnection ? "Use Connection" : "Use Global default")} ({Text(below().Value)})";

    public string ResetTip => $"Remove the override on this {level}";

    public string SourceTip => $"Where the value comes from: this {level} (Overridden){(level == OverrideLevel.Job ? ", its Connection" : "")}, or the Global default";

    [RelayCommand]
    private void Reset() => Override = null;

    internal void Refresh() => OnPropertyChanged(string.Empty);

    private static string Text(T value) => value is bool on ? SettingsTab.OnOff(on) : $"{value}";
}
