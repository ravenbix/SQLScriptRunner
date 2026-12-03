using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests.Fakes;

/// <summary>The user's answers to the prompts of a Pass or a Validation, scripted by a test, and every progress report in order.</summary>
/// <param name="password">The answer to the password prompt; null cancels it.</param>
public sealed class FakePassPrompts(string? password = "pw") : IPassPrompts
{
    private readonly TaskCompletionSource<ActivePass> pass = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Answers the password prompt. Defaults to the password given.</summary>
    public Func<Connection, Task<string?>> OnAskPassword { get; init; } = _ => Task.FromResult(password);

    /// <summary>Answers the same-Target warning. Defaults to continue.</summary>
    public Func<string, Task<bool>> OnConfirmSameTarget { get; init; } = _ => Task.FromResult(true);

    /// <summary>Runs on each report, after it is collected, on the Pass's thread.</summary>
    public Action<Execution>? OnReport { get; init; }

    /// <summary>Every report, in order. Reports come from several threads: lock it to read it while the Pass runs.</summary>
    public List<Execution> Reports { get; } = [];

    /// <summary>The Pass that these prompts serve, once <see cref="Started"/> has it. A prompt that reads it waits until then.</summary>
    public ActivePass Pass => pass.Task.WaitAsync(TimeSpan.FromSeconds(10)).Result;

    /// <summary>Gives the prompts their Pass, so a prompt can stop it. Returns the Pass.</summary>
    public ActivePass Started(ActivePass started)
    {
        pass.SetResult(started);
        return started;
    }

    public Task<string?> AskPassword(Connection connection) => OnAskPassword(connection);

    public Task<bool> ConfirmSameTarget(string warning) => OnConfirmSameTarget(warning);

    public void Report(Execution execution)
    {
        lock (Reports) Reports.Add(execution);
        OnReport?.Invoke(execution);
    }
}
