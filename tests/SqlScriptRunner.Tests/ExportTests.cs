using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>US-13: a colleague imports Jobs and Connections that someone else exported.</summary>
public sealed class ExportTests : IDisposable
{
    private readonly TempWorkspace mine = new(), theirs = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose()
    {
        mine.Dispose();
        theirs.Dispose();
    }

    private string ExportPath => Path.Combine(mine.ScriptFolder, "..", "export.json");

    /// <summary>Exports everything from <see cref="mine"/> and reads it back.</summary>
    private ExportFile ExportAll(ScriptRunner runner)
    {
        runner.Export(ExportPath, runner.Jobs().Select(j => j.Id), runner.Connections().Select(c => c.Id));
        return ScriptRunner.ReadExport(ExportPath);
    }

    private static ImportChoice All(ExportFile file) => new(file.Jobs.Select(j => j.Id).ToList(), file.Connections.Select(c => c.Id).ToList(), []);

    [Fact]
    public void An_exported_job_imports_with_its_connection_overrides_trust_option_folder_and_exclusions()
    {
        var runner = mine.Runner(target);
        var connection = runner.UpdateConnection(runner.AddConnection("Docker", "localhost,1433", "sa", "AppDb", trustServerCertificate: true)
            with { Overrides = new Overrides(Threads: 2) });
        var job = runner.UpdateJob(runner.AddJob("Release 43", connection.Id, "AppDb", @"C:\Releases\43") with
        {
            FilePattern = "*/*.sql", IncludeSubfolders = false, Exclusions = ["01/skip.sql"], Overrides = new Overrides(StopOnFailure: false),
        });

        runner.Export(ExportPath, [job.Id], []);
        var other = theirs.Runner(target);
        var file = ScriptRunner.ReadExport(ExportPath);
        other.Import(file, All(file));

        var imported = Assert.Single(other.Connections());
        Assert.Equal(connection with { Id = imported.Id }, imported);
        var importedJob = Assert.Single(other.Jobs());
        Assert.Equal(job with { Id = importedJob.Id, ConnectionId = imported.Id }, importedJob);
    }

    [Fact]
    public void An_imported_pattern_and_exclusions_with_backslashes_are_stored_with_slashes_as_a_save_stores_them()
    {
        var runner = mine.Runner(target);
        var connection = runner.AddConnection("Docker", "localhost,1433", "sa", "AppDb");
        runner.AddJob("Release 43", connection.Id, "AppDb", mine.ScriptFolder);
        var file = ExportAll(runner);
        // A file edited by hand on Windows: the Setup list compares Exclusions as stored, so they must use '/' as the listed paths do.
        file = file with { Jobs = [file.Jobs[0] with { FilePattern = @"01\*.sql", Exclusions = [@"01\skip.sql"] }] };

        var importedJob = Assert.Single(theirs.Runner(target).Import(file, All(file)));

        Assert.Equal("01/*.sql", importedJob.FilePattern);
        Assert.Equal(["01/skip.sql"], importedJob.Exclusions);
    }

    [Fact]
    public void A_relative_job_folder_is_read_against_the_export_files_folder_and_a_windows_path_is_kept()
    {
        var runner = mine.Runner(target);
        var connection = runner.AddConnection("Docker", "localhost,1433", "sa", "AppDb");
        runner.AddJob("Relative", connection.Id, "AppDb", "jobs/setup");
        runner.AddJob("Windows", connection.Id, "AppDb", @"C:\Releases\43");

        var file = ExportAll(runner);

        Assert.Equal(Path.GetFullPath(Path.Combine(mine.ScriptFolder, "..", "jobs", "setup")), file.Jobs.Single(j => j.Name == "Relative").Folder);
        Assert.Equal(@"C:\Releases\43", file.Jobs.Single(j => j.Name == "Windows").Folder);
    }

    [Fact]
    public async Task Login_names_are_exported_but_passwords_and_history_never_are_so_the_first_pass_asks_for_the_password()
    {
        mine.Script("a.sql", "select 1");
        var runner = mine.Runner(target, secrets: new FakeSecretStore());
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.UpdateConnection(connection with { PasswordRemembered = true }, "s3cret-pw");
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", mine.ScriptFolder);
        await runner.Start(job.Id, new FakePassPrompts("s3cret-pw")).Completion;

        var file = ExportAll(runner);

        var text = File.ReadAllText(ExportPath);
        Assert.Contains("deployer", text);
        Assert.DoesNotContain("s3cret", text);
        Assert.DoesNotContain("select 1", text);
        Assert.DoesNotContain("Succeeded", text);
        var other = theirs.Runner(target, secrets: new FakeSecretStore());
        var imported = Assert.Single(other.Import(file, All(file)));
        Assert.False(Assert.Single(other.Connections()).PasswordRemembered);
        Assert.Null(other.LastExecution(imported.Id));
        var asked = new List<string>();
        await other.Start(imported.Id, new FakePassPrompts
        {
            OnAskPassword = c =>
            {
                asked.Add(c.Login);
                return Task.FromResult<string?>("pw");
            },
        }).Completion;
        Assert.Equal(["deployer"], asked);
    }

    [Fact]
    public void Connections_can_be_exported_alone()
    {
        var runner = mine.Runner(target);
        var dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddConnection("Prod", "sql02", "deployer", "AppDb");
        runner.AddJob("Release 43", dev.Id, "AppDb", mine.ScriptFolder);

        runner.Export(ExportPath, [], [dev.Id]);

        var file = ScriptRunner.ReadExport(ExportPath);
        Assert.Equal(["Dev"], file.Connections.Select(c => c.Name));
        Assert.Empty(file.Jobs);
    }

    [Fact]
    public void A_chosen_job_brings_its_connection_and_items_not_chosen_stay_out()
    {
        var runner = mine.Runner(target);
        var dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddConnection("Prod", "sql02", "deployer", "AppDb");
        runner.AddJob("Release 43", dev.Id, "AppDb", mine.ScriptFolder);
        runner.AddJob("Release 44", dev.Id, "AppDb", mine.ScriptFolder);
        var file = ExportAll(runner);

        var other = theirs.Runner(target);
        other.Import(file, new ImportChoice([file.Jobs.Single(j => j.Name == "Release 44").Id], [], []));

        Assert.Equal(["Dev"], other.Connections().Select(c => c.Name));
        Assert.Equal(["Release 44"], other.Jobs().Select(j => j.Name));
    }

    [Fact]
    public void A_matching_connection_can_be_reused_or_imported_as_new()
    {
        var runner = mine.Runner(target);
        var dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddJob("Release 43", dev.Id, "AppDb", mine.ScriptFolder);
        var file = ExportAll(runner);
        var other = theirs.Runner(target, new ManualClock(new DateTimeOffset(2026, 11, 30, 12, 14, 58, TimeSpan.Zero)));
        var minePrevious = other.AddConnection("My SQL01", "SQL01", "Deployer", "Other");
        other.AddConnection("Windows SQL01", "sql01", "", "Other", signIn: SignIn.Windows);

        Assert.Equal(minePrevious, other.Match(file.Connections[0]));
        var reused = Assert.Single(other.Import(file, new ImportChoice(All(file).JobIds, [], [file.Connections[0].Id])));
        Assert.Equal(minePrevious.Id, reused.ConnectionId);
        Assert.Equal(2, other.Connections().Count);

        var asNew = Assert.Single(other.Import(file, All(file)));
        Assert.Equal("Release 43 (2026-11-30 14:14:58)", asNew.Name);
        Assert.Equal("Dev", Assert.Single(other.Connections(), c => c.Id == asNew.ConnectionId).Name);
    }

    [Fact]
    public void A_name_that_exists_gets_the_import_date_and_time_and_nothing_is_overwritten()
    {
        var runner = mine.Runner(target);
        var dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddJob("Release 43", dev.Id, "AppDb", mine.ScriptFolder);
        var file = ExportAll(runner);
        var other = theirs.Runner(target, new ManualClock(new DateTimeOffset(2026, 11, 30, 12, 14, 58, TimeSpan.Zero)));
        var existing = other.AddConnection("Dev", "sql09", "someone", "Other");
        var existingJob = other.AddJob("Release 43", existing.Id, "Other", theirs.ScriptFolder);

        other.Import(file, All(file));

        Assert.Equal(["Dev", "Dev (2026-11-30 14:14:58)"], other.Connections().Select(c => c.Name));
        Assert.Equal(["Release 43 (2026-11-30 14:14:58)", "Release 43"], other.Jobs().Select(j => j.Name));
        Assert.Equal(existing, other.Connections()[0]);
        Assert.Equal(existingJob, other.Jobs()[1]);
    }

    [Fact]
    public void Two_imported_items_whose_names_clash_get_unique_names_and_nothing_is_overwritten()
    {
        var other = theirs.Runner(target, new ManualClock(new DateTimeOffset(2026, 11, 30, 12, 14, 58, TimeSpan.Zero)));
        var existing = other.AddConnection("Dev", "sql09", "someone", "Other");
        other.AddJob("Release 43", existing.Id, "Other", theirs.ScriptFolder);
        var file = new ExportFile([new Connection(1, "Dev", "sql01", "deployer", "AppDb"), new Connection(2, "Dev", "sql02", "deployer", "AppDb")],
            [new Job(1, "Release 43", 1, "AppDb", "/scripts"), new Job(2, "Release 43", 2, "AppDb", "/scripts")]);

        other.Import(file, new ImportChoice([1, 2], [1, 2], []));

        Assert.Equal(["Dev", "Dev (2026-11-30 14:14:58)", "Dev (2026-11-30 14:14:58 2)"], other.Connections().Select(c => c.Name).ToHashSet());
        Assert.Equal(["Release 43", "Release 43 (2026-11-30 14:14:58)", "Release 43 (2026-11-30 14:14:58 2)"],
            other.Jobs().Select(j => j.Name).ToHashSet());
        Assert.Equal(["sql01", "sql02", "sql09"], other.Connections().Select(c => c.Server).Order());
    }

    [Fact]
    public void An_import_that_fails_imports_nothing()
    {
        var other = theirs.Runner(target);
        var file = new ExportFile([new Connection(1, "Dev", "sql01", "deployer", "AppDb")],
            [new Job(1, "Good", 1, "AppDb", "/scripts"), new Job(2, "Broken", 99, "AppDb", "/scripts")]);

        Assert.Throws<InvalidDataException>(() => other.Import(file, new ImportChoice([1, 2], [1], [])));

        Assert.Empty(other.Connections());
        Assert.Empty(other.Jobs());
    }

    [Fact]
    public void A_file_larger_than_10_MB_is_refused()
    {
        File.WriteAllText(ExportPath, new string(' ', 10 * 1024 * 1024 + 1));

        var ex = Assert.Throws<InvalidDataException>(() => ScriptRunner.ReadExport(ExportPath));

        Assert.Equal("This file is too large to be an export from SQL Script Runner", ex.Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"connections":[],"jobs":[]}""")]
    [InlineData("""{"format":"SQL Script Runner export","connections":[{"id":1,"server":"s","login":"","defaultDatabase":"d"}],"jobs":[]}""")]
    [InlineData("""{"format":"SQL Script Runner export","connections":[{"id":1,"name":"n","server":"s","login":"","defaultDatabase":"d","overrides":{"threads":99}}],"jobs":[]}""")]
    [InlineData("""{"format":"SQL Script Runner export","connections":[],"jobs":[{"id":1,"name":"j","connectionId":5,"database":"d","folder":"f"}]}""")]
    [InlineData("""{"format":"SQL Script Runner export","connections":[{"id":1,"name":"a","server":"s","login":"","defaultDatabase":"d"},{"id":1,"name":"b","server":"s","login":"","defaultDatabase":"d"}],"jobs":[]}""")]
    [InlineData("""{"format":"SQL Script Runner export","connections":[{"id":1,"name":"n","server":"s","login":"","defaultDatabase":"d"}],"jobs":[{"id":1,"name":"a","connectionId":1,"database":"d","folder":"f"},{"id":1,"name":"b","connectionId":1,"database":"d","folder":"f"}]}""")]
    public void A_file_that_is_not_a_valid_export_is_refused(string json)
    {
        File.WriteAllText(ExportPath, json);

        var ex = Assert.Throws<InvalidDataException>(() => ScriptRunner.ReadExport(ExportPath));

        Assert.Equal(ScriptRunner.NotAnExport, ex.Message);
    }
}
