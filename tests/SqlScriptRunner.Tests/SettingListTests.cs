using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests;

/// <summary>US-11, US-12: the setting list. A setting comes from the Job's Override, else its Connection's Override, else the Global default.</summary>
public sealed class SettingListTests
{
    private static readonly Settings Global = new(6, false, false);

    [Fact]
    public void Each_setting_comes_from_the_job_override_else_the_connection_override_else_the_global_default()
    {
        var connection = new Overrides(Threads: 8, StopOnFailure: true);
        var job = new Overrides(Threads: 2);

        Assert.Equal((2, OverrideLevel.Job), Setting.Threads.Resolve(job, connection, Global));
        Assert.Equal((true, OverrideLevel.Connection), Setting.StopOnFailure.Resolve(job, connection, Global));
        Assert.Equal((false, (OverrideLevel?)null), Setting.ValidateBeforeRunning.Resolve(job, connection, Global));
        Assert.Equal(new Settings(2, true, false), Setting.ResolveAll(job, connection, Global));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void A_threads_value_is_valid_from_1_to_32(int threads, bool valid)
    {
        Assert.Equal(valid, Setting.Valid(new Overrides(Threads: threads)));
        if (valid) Setting.Check(Global with { Threads = threads });
        else Assert.Throws<ArgumentOutOfRangeException>("Threads", () => Setting.Check(Global with { Threads = threads }));
        Assert.True(Setting.Valid(Overrides.None));
    }

}
