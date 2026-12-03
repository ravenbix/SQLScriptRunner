using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests.Fakes;

/// <summary>The user's answers to the prompts of a Pass or a Validation, scripted by a test.</summary>
/// <param name="password">The answer to the password prompt; null cancels it.</param>
public sealed partial class FakePassPrompts(string? password = "pw") : IPassPrompts
{
    private readonly TaskCompletionSource<ActivePass> pass = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Set when the test watches the reports: then the password prompt waits for Started, so no report comes before the watch.
    private bool watching = false;

    /// <summary>Answers the password prompt. Defaults to the password given.</summary>
    public Func<Connection, Task<string?>> OnAskPassword { get; init; } = _ => Task.FromResult(password);

    /// <summary>Answers the same-Target warning. Defaults to continue.</summary>
    public Func<string, Task<bool>> OnConfirmSameTarget { get; init; } = _ => Task.FromResult(true);

    /// <summary>The Pass that these prompts serve, once <see cref="Started"/> has it. A prompt that reads it waits until then.</summary>
    public ActivePass Pass => pass.Task.WaitAsync(TimeSpan.FromSeconds(10)).Result;

    /// <summary>Gives the prompts their Pass, so a prompt can stop it and the prompts can watch its reports. Returns the Pass.</summary>
    public ActivePass Started(ActivePass started)
    {
        Watch(started);
        pass.SetResult(started);
        return started;
    }

    public async Task<string?> AskPassword(Connection connection)
    {
        if (watching) await pass.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return await OnAskPassword(connection);
    }

    public Task<bool> ConfirmSameTarget(string warning) => OnConfirmSameTarget(warning);

    // In the core tests only: the App tests cannot see the Core's internal report hook.
    partial void Watch(ActivePass started);
}
