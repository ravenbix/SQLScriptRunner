namespace SqlScriptRunner.Core;

/// <summary>The values of the settings that have a Global default: the Global defaults themselves, or the values a Job uses.</summary>
/// <param name="Threads">How many Scripts run at the same time, 1 to 32.</param>
/// <param name="StopOnFailure">After a Script fails, no new Script starts and the queued ones are Cancelled.</param>
/// <param name="ValidateBeforeRunning">A Pass starts only if every Script that it will run is valid.</param>
public sealed record Settings(int Threads = 4, bool StopOnFailure = true, bool ValidateBeforeRunning = true);
