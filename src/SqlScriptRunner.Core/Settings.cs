using System.Globalization;

namespace SqlScriptRunner.Core;

/// <summary>The values of the settings that have a Global default: the Global defaults themselves, or the values a Job uses.</summary>
/// <param name="Threads">How many Scripts run at the same time, 1 to 32.</param>
/// <param name="StopOnFailure">After a Script fails, no new Script starts and the queued ones are Cancelled.</param>
/// <param name="ValidateBeforeRunning">A Pass starts only if every Script that it will run is valid.</param>
public sealed record Settings(int Threads = 4, bool StopOnFailure = true, bool ValidateBeforeRunning = true)
{
    /// <summary>The Global defaults before the user changes them, and what Restore original defaults sets.</summary>
    public static Settings Original { get; } = new();
}

/// <summary>The Overrides of a Connection or a Job. A null value follows the level below.</summary>
public sealed record Overrides(int? Threads = null, bool? StopOnFailure = null, bool? ValidateBeforeRunning = null)
{
    public static Overrides None { get; } = new();

    /// <summary>How many settings are overridden.</summary>
    public int Count => Setting.All.Count(s => s.OverrideOf(this) is not null);
}

/// <summary>Where a value comes from when it is not the Global default: an Override on a Connection or on a Job.</summary>
public enum OverrideLevel { Connection, Job }

/// <summary>
/// One setting with a Global default that a Connection or a Job can override. <see cref="All"/> is the setting list: the Store, the
/// range check and the resolution go through it.
/// </summary>
public abstract class Setting
{
    public static Setting<int> Threads { get; } = new(nameof(Settings.Threads), "Threads", "threads", s => s.Threads, o => o.Threads,
        (s, v) => s with { Threads = v }, (o, v) => o with { Threads = v }, 1, 32);

    public static Setting<bool> StopOnFailure { get; } = new(nameof(Settings.StopOnFailure), "Stop on first failure", "stop_on_failure",
        s => s.StopOnFailure, o => o.StopOnFailure, (s, v) => s with { StopOnFailure = v }, (o, v) => o with { StopOnFailure = v });

    public static Setting<bool> ValidateBeforeRunning { get; } = new(nameof(Settings.ValidateBeforeRunning), "Validate before running",
        "validate_before_running", s => s.ValidateBeforeRunning, o => o.ValidateBeforeRunning,
        (s, v) => s with { ValidateBeforeRunning = v }, (o, v) => o with { ValidateBeforeRunning = v });

    /// <summary>Every setting, in the order the forms show them.</summary>
    public static IReadOnlyList<Setting> All { get; } = [Threads, StopOnFailure, ValidateBeforeRunning];

    private protected Setting(string name, string label, string column) => (Name, Label, Column) = (name, label, column);

    /// <summary>The property name on <see cref="Settings"/> and <see cref="Overrides"/>.</summary>
    public string Name { get; }

    /// <summary>The name the user sees, for example "Stop on first failure".</summary>
    public string Label { get; }

    /// <summary>The column in the settings, connection, job and execution tables.</summary>
    internal string Column { get; }

    /// <summary>The values in effect: for each setting the Job's Override, else the Connection's Override, else the Global default.</summary>
    public static Settings ResolveAll(Overrides job, Overrides connection, Settings globalDefaults) =>
        All.Aggregate(globalDefaults, (s, setting) => (setting.OverrideOf(job) ?? setting.OverrideOf(connection)) is { } v ? setting.WithValue(s, v) : s);

    /// <summary>True when every Override is in its setting's range.</summary>
    public static bool Valid(Overrides overrides) => All.All(s => s.InRange(s.OverrideOf(overrides)));

    /// <exception cref="ArgumentOutOfRangeException">An Override is outside its setting's range.</exception>
    public static void Check(Overrides overrides) => Check(All.Select(s => (s, s.OverrideOf(overrides))));

    /// <exception cref="ArgumentOutOfRangeException">A value is outside its setting's range.</exception>
    public static void Check(Settings settings) => Check(All.Select(s => (s, (object?)s.ValueOf(settings))));

    private static void Check(IEnumerable<(Setting Setting, object? Value)> values)
    {
        foreach (var (setting, value) in values)
            if (!setting.InRange(value)) throw new ArgumentOutOfRangeException(setting.Name, value, $"{setting.Label} must be {setting.Range}.");
    }

    /// <summary>True for null, which means no Override.</summary>
    private protected abstract bool InRange(object? value);

    private protected abstract string Range { get; }

    internal abstract object? OverrideOf(Overrides overrides);

    internal abstract object ValueOf(Settings settings);

    /// <summary>The Overrides with this setting's Override replaced; null or <see cref="DBNull"/> removes it.</summary>
    internal abstract Overrides WithOverride(Overrides overrides, object? value);

    /// <summary>The values with this setting's value replaced, also from a stored integer.</summary>
    internal abstract Settings WithValue(Settings settings, object value);
}

/// <summary>A setting whose values are of type <typeparamref name="T"/>, optionally limited to <see cref="Minimum"/> to <see cref="Maximum"/>.</summary>
public sealed class Setting<T> : Setting where T : struct, IComparable<T>
{
    private readonly Func<Settings, T> value;
    private readonly Func<Overrides, T?> @override;
    private readonly Func<Settings, T, Settings> withValue;
    private readonly Func<Overrides, T?, Overrides> withOverride;

    internal Setting(string name, string label, string column, Func<Settings, T> value, Func<Overrides, T?> @override,
        Func<Settings, T, Settings> withValue, Func<Overrides, T?, Overrides> withOverride, T? minimum = null, T? maximum = null)
        : base(name, label, column) =>
        (this.value, this.@override, this.withValue, this.withOverride, Minimum, Maximum) = (value, @override, withValue, withOverride, minimum, maximum);

    public T? Minimum { get; }

    public T? Maximum { get; }

    /// <summary>The Global default before the user changes it.</summary>
    public T GlobalDefault => value(Settings.Original);

    public T Value(Settings settings) => value(settings);

    public T? Override(Overrides overrides) => @override(overrides);

    /// <summary>The value in effect and where it comes from: the Job's Override, else the Connection's, else the Global default (null).</summary>
    public (T Value, OverrideLevel? From) Resolve(Overrides job, Overrides connection, Settings globalDefaults) =>
        Override(job) is { } j ? (j, OverrideLevel.Job)
        : Override(connection) is { } c ? (c, OverrideLevel.Connection)
        : (Value(globalDefaults), null);

    private protected override bool InRange(object? value) => value is not T v ||
        (Minimum is not { } min || v.CompareTo(min) >= 0) && (Maximum is not { } max || v.CompareTo(max) <= 0);

    private protected override string Range => $"{Minimum} to {Maximum}";

    internal override object? OverrideOf(Overrides overrides) => Override(overrides);

    internal override object ValueOf(Settings settings) => Value(settings);

    internal override Overrides WithOverride(Overrides overrides, object? value) =>
        withOverride(overrides, value is null or DBNull ? null : Convert(value));

    internal override Settings WithValue(Settings settings, object value) => withValue(settings, Convert(value));

    private static T Convert(object value) => (T)System.Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
}

/// <summary>Light or dark. System follows the operating system.</summary>
public enum Appearance { System, Light, Dark }
