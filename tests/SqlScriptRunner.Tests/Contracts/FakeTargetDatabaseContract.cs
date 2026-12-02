using System.Text.RegularExpressions;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests.Contracts;

/// <summary>Keeps the fake honest: it must meet the same contract as the real adapter.</summary>
public sealed class FakeTargetDatabaseContract : TargetDatabaseContract
{
    private static readonly Target Valid = new("fake", "AppDb", "deployer", "pw");

    protected override ITargetDatabase Database { get; } = new FakeTargetDatabase
    {
        ConnectError = t =>
            t.Password != Valid.Password ? $"Login failed for user '{t.Login}'." :
            t.Database != Valid.Database ? $"Cannot open database \"{t.Database}\"." :
            null,
        BatchError = sql => Regex.Match(sql, @"raiserror\('([^']*)',\s*(\d+)") is { Success: true } m && int.Parse(m.Groups[2].Value) >= 11
            ? m.Groups[1].Value
            : null,
        WhileRunning = sql => sql.Contains("waitfor") ? Task.Delay(TimeSpan.FromMinutes(1)) : Task.CompletedTask,
        OpensTransaction = sql => sql.Contains("begin transaction") && !sql.Contains("commit"),
        ParseError = sql => sql.Contains("selec ") ? "Incorrect syntax near 'from'." : null,
        ErrorLine = sql => sql[..Regex.Match(sql, "raiserror|selec ").Index].Count(c => c == '\n') + 1,
        Messages = sql => sql.Split(';').Select(statement =>
            Regex.Match(statement, @"print '([^']*)'") is { Success: true } print ? print.Groups[1].Value :
            Regex.Match(statement, @"raiserror\('([^']*)',\s*(\d+)") is { Success: true } info && int.Parse(info.Groups[2].Value) <= 10 ? info.Groups[1].Value :
            Regex.Match(statement, @"insert .* values (.*)") is { Success: true } insert ? $"({Regex.Count(insert.Groups[1].Value, @"\(")} rows affected)" :
            null).OfType<string>(),
    };

    protected override Target ValidTarget => Valid;
}
