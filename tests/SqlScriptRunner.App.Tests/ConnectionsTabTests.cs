using SqlScriptRunner.Core;
using SqlScriptRunner.Tests;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-12 on the Connections tab: edits take effect only on Save, for every Job. Plain C#, without Avalonia.</summary>
public sealed class ConnectionsTabTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new() { ConnectError = t => t.Password == "s3cret" ? null : "Login failed for user 'deployer'." };
    private readonly ScriptRunner runner;
    private readonly Connection dev, docker;
    private readonly List<string> asked = [];

    public ConnectionsTabTests()
    {
        runner = workspace.Runner(target);
        dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        docker = runner.AddConnection("Docker", "localhost,1433", "sa", "Sales_Dev");
        runner.AddJob("Hotfix", dev.Id, "AppDb", workspace.ScriptFolder);
        runner.AddJob("Release 44", dev.Id, "AppDb_Test", workspace.ScriptFolder);
    }

    public void Dispose() => workspace.Dispose();

    /// <summary>The Connections tab with Dev selected. The unsaved changes question and the confirmation give the answers.</summary>
    private MainViewModel ViewModel(UnsavedChoice answer = UnsavedChoice.Cancel, bool confirm = false)
    {
        var viewModel = new MainViewModel(runner)
        {
            AskUnsaved = () =>
            {
                asked.Add("unsaved");
                return Task.FromResult(answer);
            },
            AskConfirm = question =>
            {
                asked.Add($"{question.Question} [{question.Act} / {question.Keep}]");
                return Task.FromResult(confirm);
            },
        };
        viewModel.GoCommand.Execute(Section.Connections);
        return viewModel;
    }

    [Fact]
    public void The_list_shows_each_connection_with_its_server_and_sign_in()
    {
        var viewModel = ViewModel();

        Assert.Equal("2", viewModel.ConnectionCountText);
        Assert.Equal([("Dev", "sql01", "SQL login deployer"), ("Docker", "localhost,1433", "SQL login sa")],
            viewModel.ConnectionItems.Select(c => (c.Name, c.Server, c.SignInText)));
        Assert.Equal("Dev", viewModel.SelectedConnection!.Name);
    }

    [Fact]
    public void A_connection_opens_with_its_saved_values_and_no_changes()
    {
        var connection = ViewModel().SelectedConnection!;

        Assert.Equal(("Dev", "sql01", "AppDb", "deployer", "", false),
            (connection.EditName, connection.EditServer, connection.EditDefaultDatabase, connection.EditLogin, connection.Password,
                connection.EditTrustServerCertificate));
        Assert.Equal(("All changes saved", false), (connection.SaveStateText, connection.IsDirty));
        Assert.False(connection.SaveCommand.CanExecute(null));
        Assert.Equal("Unavailable: there are no unsaved changes.", connection.SaveTip);
    }

    [Fact]
    public void A_typed_password_is_not_an_edit()
    {
        var connection = ViewModel().SelectedConnection!;

        connection.Password = "s3cret";

        Assert.False(connection.IsDirty);
    }

    [Fact]
    public void Save_changes_the_server_and_sign_in_for_every_job_and_not_their_database()
    {
        var viewModel = ViewModel();
        var connection = viewModel.SelectedConnection!;

        (connection.EditServer, connection.EditLogin, connection.EditDefaultDatabase, connection.EditTrustServerCertificate) =
            ("sql09", "admin", "OtherDb", true);
        Assert.Equal(("Unsaved changes", true), (connection.SaveStateText, connection.IsDirty));
        Assert.Equal("sql01", runner.Connections()[0].Server);
        connection.SaveCommand.Execute(null);

        Assert.Equal(new Connection(dev.Id, "Dev", "sql09", "admin", "OtherDb", true), runner.Connections()[0]);
        Assert.Equal(("sql09", "SQL login admin", false), (connection.Server, connection.SignInText, connection.IsDirty));
        Assert.All(viewModel.Jobs, job =>
        {
            Assert.Equal(("sql09", "SQL login admin", "sql09, SQL login admin"), (job.Connection.Server, job.SignInText, job.SetupServerText));
            Assert.False(job.IsDirty);
        });
        Assert.Equal(["AppDb_Test", "AppDb"], viewModel.Jobs.Select(j => j.SetupDatabase));
        Assert.Contains(viewModel.Connections, c => c.Server == "sql09");
    }

    [Fact]
    public void Save_with_an_empty_server_keeps_the_edits_and_says_why()
    {
        var connection = ViewModel().SelectedConnection!;

        connection.EditServer = " ";
        connection.SaveCommand.Execute(null);

        Assert.Equal("Enter a name, a server and a login.", connection.SaveError);
        Assert.True(connection.IsDirty);
        Assert.Equal("sql01", runner.Connections()[0].Server);
    }

    [Fact]
    public void Discard_returns_to_the_last_saved_state()
    {
        var connection = ViewModel().SelectedConnection!;
        (connection.EditName, connection.EditTrustServerCertificate) = ("Dev 2", true);

        connection.DiscardCommand.Execute(null);

        Assert.Equal(("Dev", false, false), (connection.EditName, connection.EditTrustServerCertificate, connection.IsDirty));
    }

    [Fact]
    public async Task Selecting_another_connection_with_unsaved_changes_asks_and_cancel_keeps_the_edits()
    {
        var viewModel = ViewModel(UnsavedChoice.Cancel);
        var edited = viewModel.SelectedConnection!;
        edited.EditName = "Dev 2";

        viewModel.SelectedConnection = viewModel.ConnectionItems[1];
        await viewModel.Switching;

        Assert.Equal(["unsaved"], asked);
        Assert.Same(edited, viewModel.SelectedConnection);
        Assert.Equal("Dev 2", edited.EditName);
    }

    [Fact]
    public async Task Leaving_the_connections_tab_after_discard_changes_drops_the_edits()
    {
        var viewModel = ViewModel(UnsavedChoice.DiscardChanges);
        var edited = viewModel.SelectedConnection!;
        edited.EditName = "Dev 2";

        await viewModel.GoCommand.ExecuteAsync(Section.Jobs);

        Assert.Equal(["unsaved"], asked);
        Assert.True(viewModel.IsJobs);
        Assert.Equal(("Dev", false), (edited.EditName, edited.IsDirty));
    }

    [Fact]
    public async Task Test_connection_uses_the_typed_password_and_the_values_on_screen()
    {
        var connection = ViewModel().SelectedConnection!;
        Target? tested = null;
        var connectError = target.ConnectError;
        target.ConnectError = t => connectError(tested = t);

        await connection.TestCommand.ExecuteAsync(null);
        Assert.Equal(("The connection failed. Login failed for user 'deployer'.", "Failed"), (connection.TestResult, connection.TestKey));

        (connection.Password, connection.EditServer) = ("s3cret", "sql09");
        await connection.TestCommand.ExecuteAsync(null);
        Assert.Equal(("Connected.", "Succeeded"), (connection.TestResult, connection.TestKey));
        Assert.Equal(new Target("sql09", "AppDb", "deployer", "s3cret"), tested);
    }

    [Fact]
    public void Jobs_that_use_the_connection_are_listed_and_it_cannot_be_deleted()
    {
        var viewModel = ViewModel();
        var connection = viewModel.SelectedConnection!;

        Assert.Equal("Hotfix, Release 44", connection.JobsText);
        Assert.False(connection.DeleteCommand.CanExecute(null));
        Assert.Equal("Unavailable: 2 Jobs use this Connection. Move them to another Connection first.", connection.DeleteTip);
    }

    [Fact]
    public async Task Deleting_an_unused_connection_asks_and_no_keeps_it()
    {
        var viewModel = ViewModel(confirm: false);
        viewModel.SelectedConnection = viewModel.ConnectionItems[1];
        var connection = viewModel.SelectedConnection!;
        Assert.Equal("No Job uses this Connection.", connection.JobsText);

        await connection.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(["Delete the Connection 'Docker'? [Delete / Keep]"], asked);
        Assert.Equal(2, runner.Connections().Count);
    }

    [Fact]
    public async Task Deleting_an_unused_connection_after_yes_removes_it()
    {
        var viewModel = ViewModel(confirm: true);
        viewModel.SelectedConnection = viewModel.ConnectionItems[1];

        await viewModel.SelectedConnection!.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(["Dev"], runner.Connections().Select(c => c.Name));
        Assert.Equal(["Dev"], viewModel.ConnectionItems.Select(c => c.Name));
        Assert.Equal(["Dev"], viewModel.Connections.Select(c => c.Name));
        Assert.Equal(("1", "Dev"), (viewModel.ConnectionCountText, viewModel.SelectedConnection!.Name));
    }

    [Fact]
    public async Task New_connection_adds_it_to_the_list_and_selects_it()
    {
        var viewModel = ViewModel();
        viewModel.AskNewConnection = () => Task.FromResult<Connection?>(runner.AddConnection("Archive", "sql03", "reader", "Archive"));

        await viewModel.NewConnectionCommand.ExecuteAsync(null);

        Assert.Equal(("3", "Archive"), (viewModel.ConnectionCountText, viewModel.SelectedConnection!.Name));
        Assert.Contains(viewModel.Connections, c => c.Name == "Archive");
    }

    [Fact]
    public async Task Edit_connection_on_setup_opens_the_connection_on_the_connections_tab()
    {
        var viewModel = new MainViewModel(runner);
        viewModel.SelectedJob = viewModel.Jobs.Single(j => j.Name == "Hotfix");

        await viewModel.EditConnectionCommand.ExecuteAsync(viewModel.SelectedJob.SetupConnection);
        Assert.Equal((true, "Dev"), (viewModel.IsConnections, viewModel.SelectedConnection!.Name));

        await viewModel.GoCommand.ExecuteAsync(Section.Jobs);
        await viewModel.EditConnectionCommand.ExecuteAsync(docker);
        Assert.Equal((true, "Docker"), (viewModel.IsConnections, viewModel.SelectedConnection!.Name));
    }

    [Fact]
    public async Task Edit_connection_with_unsaved_job_edits_asks_first()
    {
        var viewModel = ViewModel(UnsavedChoice.Cancel);
        await viewModel.GoCommand.ExecuteAsync(Section.Jobs);
        viewModel.SelectedJob!.SetupName = "Release 45";

        await viewModel.EditConnectionCommand.ExecuteAsync(docker);

        Assert.Equal(["unsaved"], asked);
        Assert.True(viewModel.IsJobs);
    }
}
