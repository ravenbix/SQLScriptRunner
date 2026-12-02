using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests.Contracts;

/// <summary>What the core expects of every target database adapter. Subclasses supply the adapter and a valid target.</summary>
public abstract class TargetDatabaseContract
{
    protected abstract ITargetDatabase Database { get; }

    /// <summary>A target whose server, database, login and password are all valid.</summary>
    protected abstract Target ValidTarget { get; }

    [Fact]
    public async Task A_batch_without_errors_succeeds()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);

        Assert.Null(await session.ExecuteBatchAsync("print 'hello'; select 1 as x;"));
    }

    [Fact]
    public async Task A_batch_error_with_severity_11_or_higher_fails_with_its_message()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);

        var error = await session.ExecuteBatchAsync("raiserror('Deploy check failed', 16, 1);");

        Assert.Contains("Deploy check failed", error?.Message);
    }

    [Fact]
    public async Task A_batch_error_gives_its_line_in_the_batch()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);

        var error = await session.ExecuteBatchAsync("print 'one';\n\nraiserror('Third line', 16, 1);\n");

        Assert.Equal(3, error?.Line);
    }

    [Fact]
    public async Task A_message_with_severity_10_or_lower_is_not_an_error()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);

        Assert.Null(await session.ExecuteBatchAsync("raiserror('Just information', 10, 1);"));
    }

    [Fact]
    public async Task Print_informational_messages_and_row_counts_are_reported_in_order()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);
        var messages = new List<string>();

        var error = await session.ExecuteBatchAsync(
            "print 'Step 1'; raiserror('Just information', 10, 1); create table #t (x int); insert #t values (1), (2), (3);",
            messages.Add);

        Assert.Null(error);
        Assert.Equal(["Step 1", "Just information", "(3 rows affected)"], messages);
    }

    [Fact]
    public async Task A_wrong_password_fails_to_connect_with_a_reason()
    {
        var error = await Assert.ThrowsAsync<TargetConnectionException>(
            () => Database.ConnectAsync(ValidTarget with { Password = ValidTarget.Password + "-wrong" }));

        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public async Task A_missing_database_fails_to_connect_with_a_reason()
    {
        var error = await Assert.ThrowsAsync<TargetConnectionException>(
            () => Database.ConnectAsync(ValidTarget with { Database = "ssr_missing_" + Guid.NewGuid().ToString("N") }));

        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public async Task A_SQL_login_session_reports_that_login_the_server_name_and_its_database()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);

        var identity = await session.IdentityAsync();

        Assert.Equal(ValidTarget.Login, identity.Login);
        Assert.False(string.IsNullOrWhiteSpace(identity.ServerName));
        Assert.Equal(ValidTarget.Database, identity.Database, ignoreCase: true);
    }

    [Fact]
    public async Task Rollback_ends_a_transaction_that_a_batch_left_open_and_says_whether_one_was_open()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);
        Assert.False(await session.RollbackAsync());

        Assert.Null(await session.ExecuteBatchAsync("begin transaction;"));

        Assert.True(await session.RollbackAsync());
        Assert.False(await session.RollbackAsync());
    }

    [Fact]
    public async Task Cancelling_a_running_batch_stops_it_and_the_session_can_still_roll_back()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => session.ExecuteBatchAsync("begin transaction; waitfor delay '00:01:00';", cancellationToken: cancel.Token));

        Assert.True(await session.RollbackAsync());
    }

    [Fact]
    public async Task Parsing_a_batch_executes_nothing()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);

        // Executed, the raiserror would fail the batch.
        Assert.Null(await session.ParseBatchAsync("print 'Not run';\nraiserror('Not raised', 16, 1);"));
    }

    [Fact]
    public async Task A_syntax_error_in_a_parsed_batch_fails_with_its_message_and_its_line()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);

        var error = await session.ParseBatchAsync("select 1;\n\nselec from;\n");

        Assert.False(string.IsNullOrWhiteSpace(error?.Message));
        Assert.Equal(3, error?.Line);
    }

    [Fact]
    public async Task After_parsing_the_session_executes_batches_again()
    {
        await using var session = await Database.ConnectAsync(ValidTarget);
        Assert.NotNull(await session.ParseBatchAsync("selec from;"));
        Assert.Null(await session.ParseBatchAsync("select 1;"));

        var error = await session.ExecuteBatchAsync("raiserror('Runs again', 16, 1);");

        Assert.Contains("Runs again", error?.Message);
    }

    [Fact]
    public async Task A_finished_batch_stays_committed_for_the_next_session()
    {
        var table = "contract_" + Guid.NewGuid().ToString("N");
        await using (var first = await Database.ConnectAsync(ValidTarget))
            Assert.Null(await first.ExecuteBatchAsync($"create table dbo.{table} (x int); insert dbo.{table} values (1);"));

        await using var second = await Database.ConnectAsync(ValidTarget);

        Assert.Null(await second.ExecuteBatchAsync($"select x from dbo.{table};"));
    }
}
