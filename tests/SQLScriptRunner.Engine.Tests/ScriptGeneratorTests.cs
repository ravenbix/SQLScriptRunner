using System;
using System.IO;
using System.Linq;
using ScriptGenerator;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class ScriptGeneratorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly StringWriter _error = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private string[] Scripts() =>
        Directory.GetFiles(_folder, "*.sql", SearchOption.AllDirectories);

    [Fact]
    public void The_arguments_set_the_output_folder_the_Script_count_and_the_folder_depth()
    {
        var exitCode = Generator.Run([_folder, "250", "2"], _error);

        Assert.Equal(0, exitCode);
        Assert.Equal(250, Scripts().Length);
        Assert.All(Scripts(), script => Assert.Equal(
            2,
            Path.GetRelativePath(_folder, Path.GetDirectoryName(script)!)
                .Split(Path.DirectorySeparatorChar).Length));
        Assert.True(Scripts().Select(Path.GetDirectoryName).Distinct().Count() > 1);
    }

    [Fact]
    public void Each_Script_has_Batches_with_GO()
    {
        Generator.Run([_folder, "3", "0"], _error);

        Assert.All(Scripts(), script =>
            Assert.True(File.ReadAllLines(script).Count(line => line == "GO") >= 2));
    }

    [Fact]
    public void The_fail_option_makes_each_Nth_Script_fail()
    {
        var exitCode = Generator.Run([_folder, "250", "1", "--fail-every", "10"], _error);

        Assert.Equal(0, exitCode);
        Assert.Equal(25, Scripts().Count(script => File.ReadAllText(script).Contains("THROW")));
    }

    [Fact]
    public void The_slow_option_makes_each_Nth_Script_wait()
    {
        var exitCode = Generator.Run([_folder, "250", "1", "--slow-every", "7", "--fail-every", "10"], _error);

        Assert.Equal(0, exitCode);
        Assert.Equal(35, Scripts().Count(script => File.ReadAllText(script).Contains("WAITFOR DELAY")));
        Assert.Equal(25, Scripts().Count(script => File.ReadAllText(script).Contains("THROW")));
    }

    [Fact]
    public void With_no_option_no_Script_fails_and_no_Script_waits()
    {
        Generator.Run([_folder, "20", "1"], _error);

        Assert.DoesNotContain(Scripts(), script => File.ReadAllText(script).Contains("THROW"));
        Assert.DoesNotContain(Scripts(), script => File.ReadAllText(script).Contains("WAITFOR"));
    }

    [Theory]
    [InlineData()]
    [InlineData("out", "0", "1")]
    [InlineData("out", "ten", "1")]
    [InlineData("out", "10", "-1")]
    [InlineData("out", "10", "1", "--fail-every")]
    [InlineData("out", "10", "1", "--fail-every", "0")]
    [InlineData("out", "10", "1", "--unknown", "2")]
    public void Wrong_arguments_give_the_usage_text_and_write_nothing(params string[] args)
    {
        if (args.Length > 0)
        {
            args[0] = _folder;
        }

        var exitCode = Generator.Run(args, _error);

        Assert.Equal(1, exitCode);
        Assert.Contains("Usage:", _error.ToString());
        Assert.False(Directory.Exists(_folder));
    }
}
