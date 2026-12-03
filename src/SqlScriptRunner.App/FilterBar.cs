using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The filters of the Setup list.</summary>
public enum SetupFilter { All, New, Excluded }

/// <summary>The filters of the Scripts pane: All, or the Scripts with one status.</summary>
public enum ScriptFilter
{
    All = -1,
    Running = ScriptStatus.Running,
    Queued = ScriptStatus.Queued,
    Succeeded = ScriptStatus.Succeeded,
    Failed = ScriptStatus.Failed,
    Cancelled = ScriptStatus.Cancelled,
}

/// <summary>The filters of the Validate tab's list.</summary>
public enum ValidationFilter { All, Valid, Invalid, New }

/// <summary>
/// Filter chips over a list: the chosen filter, each filter's name with how many items it shows, and the items it shows. The first
/// filter shows every item.
/// </summary>
public sealed partial class FilterBar<T, TFilter> : ObservableObject where TFilter : struct, Enum
{
    private readonly Func<T, TFilter, bool> shows;
    private readonly TFilter[] filters;

    /// <param name="shows">True when the filter, never the first one, shows the item.</param>
    /// <param name="filters">Each filter with the tooltip of its chip, in the order the chips show.</param>
    public FilterBar(Func<T, TFilter, bool> shows, params (TFilter Filter, string Tip)[] filters)
    {
        this.shows = shows;
        this.filters = [.. filters.Select(f => f.Filter)];
        Chips = [.. filters.Select(f => new FilterChip(f.Tip, () => Value = f.Filter))];
        Value = this.filters[0];
        OnValueChanged(Value); // also when the first filter is the default value, so the setter did not change it
        Refresh();
    }

    public IReadOnlyList<FilterChip> Chips { get; }

    /// <summary>The items in their order. Set them again when the list is replaced, or call <see cref="Refresh"/> when they change in place.</summary>
    public IReadOnlyList<T> Items
    {
        get;
        set
        {
            field = value;
            Count();
            OnPropertyChanged(nameof(Visible));
        }
    } = [];

    /// <summary>The chosen filter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Visible))]
    public partial TFilter Value { get; set; }

    /// <summary>
    /// The items that the chosen filter shows: <see cref="Items"/> itself for the first filter, so a list that tracks its changes, or a
    /// long list, is not copied.
    /// </summary>
    public IReadOnlyList<T> Visible => Of(Value);

    public bool Shows(T item) => IsAll(Value) || shows(item, Value);

    /// <summary>
    /// Counts the items again and, under a filter other than the first, shows its items again. Under the first filter <see cref="Visible"/>
    /// is still <see cref="Items"/>, so it does not change: the Scripts pane keeps its selection while a Pass reports progress.
    /// </summary>
    public void Refresh()
    {
        Count();
        if (!IsAll(Value)) OnPropertyChanged(nameof(Visible));
    }

    private void Count()
    {
        foreach (var (chip, filter) in Chips.Zip(filters)) chip.Text = $"{filter} {Of(filter).Count}";
    }

    partial void OnValueChanged(TFilter value)
    {
        foreach (var (chip, filter) in Chips.Zip(filters)) chip.IsOn = filter.Equals(value);
    }

    private bool IsAll(TFilter filter) => filter.Equals(filters[0]);

    private IReadOnlyList<T> Of(TFilter filter) => IsAll(filter) ? Items : Items.Where(item => shows(item, filter)).ToList();
}

/// <summary>A chip of a filter bar: the filter's name and count, on while the filter is chosen.</summary>
public sealed partial class FilterChip(string tip, Action show) : ObservableObject
{
    [ObservableProperty] public partial string Text { get; internal set; } = "";

    [ObservableProperty] public partial bool IsOn { get; internal set; }

    public string Tip { get; } = tip;

    [RelayCommand]
    private void Show() => show();
}
