using Avalonia.Headless.XUnit;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-13: Import and Export in the app header.</summary>
public sealed class TransferTests : IDisposable
{
    private readonly Screens screens = new(), colleague = new();
    private readonly List<string> asked = [];

    public void Dispose()
    {
        screens.Dispose();
        colleague.Dispose();
    }

    private string ExportPath => Path.Combine(screens.Folder("exports"), "release.json");

    /// <summary>The colleague's export of Release 44 on SQL01 test, with the folder they use.</summary>
    private string ColleagueExport()
    {
        var runner = colleague.Runner;
        var test = runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        runner.AddConnection("Local Docker", "localhost", "sa", "Sales_Dev");
        var job = runner.AddJob("Release 44", test.Id, "Sales", colleague.Folder("release-44", ("01.sql", "select 1")));
        var path = ExportPath;
        runner.Export(path, [job.Id], runner.Connections().Select(c => c.Id));
        return path;
    }

    private MainViewModel ViewModel(string? file, Func<TransferChoice, bool>? choose = null) => new(screens.Runner)
    {
        AskOpenExport = () =>
        {
            asked.Add("open");
            return Task.FromResult(file);
        },
        AskSaveExport = () => Task.FromResult(file),
        AskUnsaved = () =>
        {
            asked.Add("unsaved");
            return Task.FromResult(UnsavedChoice.Cancel);
        },
        AskTransfer = choice =>
        {
            asked.Add(choice.Title);
            return Task.FromResult(choose?.Invoke(choice) ?? true);
        },
    };

    [AvaloniaFact]
    public async Task Import_shows_the_file_content_and_brings_in_the_chosen_items_reusing_a_matching_connection()
    {
        var file = ColleagueExport();
        var mine = screens.Runner.AddConnection("My SQL01", "SQL01", "deploy_svc", "Sales");
        screens.Runner.AddJob("Old job", mine.Id, "Sales", screens.Folder("old"));
        TransferChoice? shown = null;
        var viewModel = ViewModel(file, choice =>
        {
            shown = choice;
            choice.Connections.Single(p => p.Name == "Local Docker").IsChosen = false;
            return true;
        });

        await viewModel.ImportCommand.ExecuteAsync(null);

        Assert.Equal(["open", "Import"], asked);
        Assert.Equal(["Release 44"], shown!.Jobs.Select(p => p.Name));
        Assert.Equal("My SQL01", shown.Connections.Single(p => p.Name == "SQL01 test").Match);
        Assert.Null(shown.Connections.Single(p => p.Name == "Local Docker").Match);
        Assert.Equal(["My SQL01"], viewModel.ConnectionItems.Select(c => c.Name));
        Assert.Equal("Release 44", viewModel.SelectedJob!.Name);
        Assert.Equal("My SQL01", viewModel.SelectedJob.Connection.Name);
        Assert.Equal(["Release 44", "Old job"], viewModel.Jobs.Select(j => j.Name));
    }

    [AvaloniaFact]
    public async Task Import_with_unsaved_changes_asks_first_and_cancel_stops_it()
    {
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 43", connection.Id, "Sales", screens.Folder("release-43"));
        var viewModel = ViewModel(ColleagueExport());
        viewModel.SelectedJob!.SetupFolder = screens.Folder("elsewhere");

        await viewModel.ImportCommand.ExecuteAsync(null);

        Assert.Equal(["unsaved"], asked);
        Assert.Equal(["Release 43"], viewModel.Jobs.Select(j => j.Name));
    }

    [AvaloniaFact]
    public async Task A_file_larger_than_10_MB_is_refused_in_the_band_under_the_header()
    {
        var path = ExportPath;
        File.WriteAllText(path, new string(' ', 10 * 1024 * 1024 + 1));
        var viewModel = ViewModel(path);

        await viewModel.ImportCommand.ExecuteAsync(null);

        Assert.Equal(["open"], asked);
        Assert.Equal("This file is too large to be an export from SQL Script Runner", viewModel.TransferError);
        viewModel.DismissTransferErrorCommand.Execute(null);
        Assert.Null(viewModel.TransferError);
    }

    [AvaloniaFact]
    public async Task Export_offers_the_selected_job_ticked_and_writes_the_chosen_items()
    {
        var test = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        var docker = screens.Runner.AddConnection("Local Docker", "localhost", "sa", "Sales_Dev");
        screens.Runner.AddJob("Hotfix 43.2", docker.Id, "Sales_Dev", screens.Folder("hotfix"));
        screens.Runner.AddJob("Release 44", test.Id, "Sales", screens.Folder("release-44"));
        var path = ExportPath;
        var viewModel = ViewModel(path, choice =>
        {
            Assert.Equal([true, false], choice.Jobs.Select(p => p.IsChosen));
            Assert.All(choice.Connections, p => Assert.False(p.IsChosen));
            // Local Docker, SQL01 test: Release 44 brings SQL01 test, so it shows ticked, cannot be unticked and has the note.
            Assert.Equal([false, true], choice.Connections.Select(p => p.IsIncluded));
            Assert.Equal([false, true], choice.Connections.Select(p => p.IsTicked));
            var changed = new List<string?>();
            choice.Connections[0].PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            choice.Jobs[1].IsChosen = true; // Hotfix 43.2 brings Local Docker
            Assert.Equal([true, true], choice.Connections.Select(p => p.IsIncluded));
            Assert.Contains(nameof(Pick.IsTicked), changed);
            choice.Jobs[0].IsChosen = false;
            Assert.Equal([true, false], choice.Connections.Select(p => p.IsTicked));
            choice.Jobs[0].IsChosen = true;
            choice.Jobs[1].IsChosen = false;
            return true;
        });

        await viewModel.ExportCommand.ExecuteAsync(null);

        Assert.Equal(["Export"], asked);
        var file = ScriptRunner.ReadExport(path);
        Assert.Equal(["Release 44"], file.Jobs.Select(j => j.Name));
        Assert.Equal(["SQL01 test"], file.Connections.Select(c => c.Name));
    }
}
