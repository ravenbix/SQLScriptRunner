namespace SqlScriptRunner.App;

/// <summary>A Job or Connection that the user can tick in the Import or Export dialog.</summary>
/// <param name="Match">The name of the user's Connection that matches an imported one (same server, sign-in method and login); else null.</param>
public sealed record Pick(long Id, string Name, string Detail, string? Match = null)
{
    public bool IsChosen { get; set; } = true;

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
