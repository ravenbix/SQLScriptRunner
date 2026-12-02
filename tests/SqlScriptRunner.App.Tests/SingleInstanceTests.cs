namespace SqlScriptRunner.App.Tests;

/// <summary>One instance for each user and data folder (US-7). CI runs these on Windows, macOS and Linux.</summary>
public sealed class SingleInstanceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ssr-instance-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task A_second_launch_with_the_same_data_folder_does_not_start_and_brings_the_open_window_to_the_front()
    {
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = SingleInstance.Start(Folder("data"), activated.SetResult);

        var second = SingleInstance.Start(Folder("data"), () => { });

        Assert.NotNull(first);
        Assert.Null(second);
        await activated.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void A_launch_with_another_data_folder_starts_a_separate_instance()
    {
        using var first = SingleInstance.Start(Folder("data"), () => { });
        using var other = SingleInstance.Start(Folder("smoke"), () => { });

        Assert.NotNull(first);
        Assert.NotNull(other);
    }

    [Fact]
    public void After_the_instance_ends_the_next_launch_starts()
    {
        SingleInstance.Start(Folder("data"), () => { })!.Dispose();

        using var next = SingleInstance.Start(Folder("data"), () => { });

        Assert.NotNull(next);
    }

    private string Folder(string name) => Path.Combine(root, name);
}
