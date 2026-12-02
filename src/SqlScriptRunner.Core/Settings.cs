namespace SqlScriptRunner.Core;

/// <summary>The values of the settings that have a Global default: the Global defaults themselves, or the values a Job uses.</summary>
/// <param name="Threads">How many Scripts run at the same time, 1 to <see cref="MaxThreads"/>.</param>
/// <param name="StopOnFailure">After a Script fails, no new Script starts and the queued ones are Cancelled.</param>
/// <param name="ValidateBeforeRunning">A Pass starts only if every Script that it will run is valid.</param>
public sealed record Settings(int Threads = 4, bool StopOnFailure = true, bool ValidateBeforeRunning = true)
{
    public const int MaxThreads = 32;

    /// <summary>The Global defaults before the user changes them, and what Restore original defaults sets.</summary>
    public static Settings Original { get; } = new();
}

/// <summary>The Overrides of a Connection or a Job. A null value follows the level below.</summary>
public sealed record Overrides(int? Threads = null, bool? StopOnFailure = null, bool? ValidateBeforeRunning = null)
{
    public static Overrides None { get; } = new();

    /// <summary>How many settings are overridden.</summary>
    public int Count => (Threads is null ? 0 : 1) + (StopOnFailure is null ? 0 : 1) + (ValidateBeforeRunning is null ? 0 : 1);

    /// <summary>The values from the level below, with these Overrides on top.</summary>
    public Settings Over(Settings below) =>
        new(Threads ?? below.Threads, StopOnFailure ?? below.StopOnFailure, ValidateBeforeRunning ?? below.ValidateBeforeRunning);
}

/// <summary>Light or dark. System follows the operating system.</summary>
public enum Appearance { System, Light, Dark }
