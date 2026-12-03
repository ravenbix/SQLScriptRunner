using CommunityToolkit.Mvvm.ComponentModel;

namespace SqlScriptRunner.App;

/// <summary>A Job or Connection that the user can tick in the Import or Export dialog.</summary>
/// <param name="match">The name of the user's Connection that matches an imported one (same server, sign-in method and login); else null.</param>
public sealed partial class Pick(long id, string name, string detail, string? match = null) : ObservableObject
{
    private readonly List<Pick> broughtBy = [];

    public long Id => id;
    public string Name => name;
    public string Detail => detail;
    public string? Match => match;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTicked))]
    public partial bool IsChosen { get; set; } = true;

    partial void OnIsChosenChanged(bool value) => Brings?.IncludedChanged();

    /// <summary>On a Job: the Connection that the Job brings when it is chosen (Export).</summary>
    public Pick? Brings
    {
        get;
        init
        {
            field = value;
            value?.broughtBy.Add(this);
        }
    }

    /// <summary>On a Connection: a chosen Job brings it, so it is exported whether it is ticked or not.</summary>
    public bool IsIncluded => broughtBy.Any(j => j.IsChosen);

    /// <summary>The tick box: ticked when chosen or included. An included Connection cannot be unticked.</summary>
    public bool IsTicked
    {
        get => IsChosen || IsIncluded;
        set => IsChosen = value;
    }

    public string TickTip => IsIncluded ? "Unavailable: a ticked Job brings this Connection. Untick the Job to choose it." : "Tick to include it";

    private void IncludedChanged()
    {
        OnPropertyChanged(nameof(IsIncluded));
        OnPropertyChanged(nameof(IsTicked));
        OnPropertyChanged(nameof(TickTip));
    }

    /// <summary>Use the matching Connection instead of importing a new one.</summary>
    public bool Reuse { get; set; } = true;

    public bool HasMatch => Match is not null;

    public string ReuseText => $"Use my Connection {Match} instead of a new one";
}

/// <summary>What the Import or Export dialog shows. The dialog ticks the <see cref="Pick"/>s in place.</summary>
public sealed record TransferChoice(string Title, string Intro, string Action, string ActionTip, IReadOnlyList<Pick> Jobs, IReadOnlyList<Pick> Connections)
{
    public List<long> ChosenJobs => Jobs.Where(p => p.IsChosen).Select(p => p.Id).ToList();

    public List<long> ChosenConnections => Connections.Where(p => p.IsChosen).Select(p => p.Id).ToList();

    public bool HasJobs => Jobs.Count > 0;

    public bool HasConnections => Connections.Count > 0;
}
