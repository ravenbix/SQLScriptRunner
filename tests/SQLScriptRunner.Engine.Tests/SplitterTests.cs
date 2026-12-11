using System.Linq;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public class SplitterTests
{
    private static string[] Texts(string script) =>
        Splitter.Split(script).Batches.Select(batch => batch.Text).ToArray();

    private static int[] Lines(string script) =>
        Splitter.Split(script).Batches.Select(batch => batch.Line).ToArray();

    [Fact]
    public void A_script_with_no_GO_is_one_Batch_at_line_1_with_count_1()
    {
        var result = Splitter.Split("SELECT 1");

        Assert.Equal([new Batch("SELECT 1", 1, 1)], result.Batches);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void An_empty_script_has_no_Batch()
    {
        Assert.Empty(Splitter.Split("").Batches);
    }

    [Theory]
    [InlineData("GO")]
    [InlineData("go")]
    [InlineData("Go")]
    [InlineData("gO")]
    [InlineData("  GO")]
    [InlineData("\tGO  ")]
    public void A_GO_line_ends_the_Batch(string goLine)
    {
        var result = Splitter.Split($"SELECT 1\n{goLine}\nSELECT 2");

        Assert.Equal([new Batch("SELECT 1", 1, 1), new Batch("SELECT 2", 3, 1)], result.Batches);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void CRLF_counts_one_time()
    {
        var result = Splitter.Split("SELECT 1\r\nGO\r\nSELECT 2\r\n");

        Assert.Equal([new Batch("SELECT 1", 1, 1), new Batch("SELECT 2", 3, 1)], result.Batches);
    }

    [Fact]
    public void A_CR_alone_does_not_count_as_a_line()
    {
        Assert.Equal([1, 3], Lines("SELECT 1\rSELECT 2\nGO\nSELECT 3"));
    }

    [Fact]
    public void A_Batch_starts_on_the_line_after_its_GO_line_and_keeps_its_first_lines()
    {
        // The server counts from the first line that it gets: its line 3 is file line 5.
        var result = Splitter.Split("SELECT 1\nGO\n\n\nSELECT 2");

        Assert.Equal(new Batch("\n\nSELECT 2", 3, 1), result.Batches[1]);
    }

    [Theory]
    [InlineData("SELECT 'a\nGO\nb'")]
    [InlineData("SELECT 'it''s\nGO\n'")]
    [InlineData("SELECT N'a\nGO\nb'")]
    [InlineData("SELECT [a\nGO\nb]")]
    [InlineData("SELECT [a]]\nGO\n]")]
    [InlineData("SELECT \"a\nGO\nb\"")]
    [InlineData("SELECT \"a\"\"\nGO\n\"")]
    [InlineData("SELECT 1 /*\nGO\n*/")]
    [InlineData("SELECT 1 /* /* */\nGO\n*/")]
    [InlineData("SELECT 1 /* /* /* */ */\nGO\n*/")]
    [InlineData("SELECT 1\n-- GO\nSELECT 2")]
    [InlineData("SELECT 1 -- note\\\n-- GO")]
    public void GO_inside_a_string_an_identifier_or_a_comment_is_not_a_GO_line(string script)
    {
        var result = Splitter.Split(script);

        Assert.Equal([script], result.Batches.Select(batch => batch.Text));
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData("SELECT 'a'\nGO\nSELECT 2")]
    [InlineData("SELECT [a]\nGO\nSELECT 2")]
    [InlineData("SELECT \"a\"\nGO\nSELECT 2")]
    [InlineData("SELECT 1 -- it's\nGO\nSELECT 2")]
    [InlineData("SELECT 1 /* it's [ \" */\nGO\nSELECT 2")]
    [InlineData("SELECT '--'\nGO\nSELECT 2")]
    [InlineData("SELECT '/*'\nGO\nSELECT 2")]
    [InlineData("SELECT [--]\nGO\nSELECT 2")]
    [InlineData("SELECT '[', '\"'\nGO\nSELECT 2")]
    [InlineData("SELECT 1 /* /* */ */\nGO\nSELECT 2")]
    [InlineData("SELECT 1 -- /*\nGO\nSELECT 2")]
    public void A_GO_line_after_a_closed_construct_ends_the_Batch(string script)
    {
        var result = Splitter.Split(script);

        Assert.Equal(2, result.Batches.Count);
        Assert.Equal("SELECT 2", result.Batches[1].Text);
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData("GOTO label")]
    [InlineData("GOx")]
    [InlineData("go.dbo.MyTable")]
    [InlineData("GO_1")]
    [InlineData("/* x */ GO")]
    [InlineData("SELECT 1 GO")]
    public void A_line_that_is_not_a_GO_line_is_SQL(string line)
    {
        var result = Splitter.Split($"SELECT 1\n{line}\nSELECT 2");

        Assert.Equal([$"SELECT 1\n{line}\nSELECT 2"], result.Batches.Select(batch => batch.Text));
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData("GO 5", 5)]
    [InlineData("go 5", 5)]
    [InlineData("GO\t5  ", 5)]
    [InlineData("GO 5 -- note", 5)]
    [InlineData("GO 5-- note", 5)]
    [InlineData("GO 5 /* a */ /* b */ -- c", 5)]
    [InlineData("GO /* note */", 1)]
    [InlineData("GO/* note */", 1)]
    [InlineData("GO /* /* nested */ */", 1)]
    [InlineData("GO /* note */ 5", 5)]
    [InlineData("GO-- note", 1)]
    [InlineData("GO -- 5", 1)]
    [InlineData("GO 1", 1)]
    [InlineData("GO 2147483647", 2147483647)]
    public void A_GO_line_gives_its_count_to_the_Batch_before_it(string goLine, int count)
    {
        var result = Splitter.Split($"SELECT 1\n{goLine}\nSELECT 2");

        Assert.Equal([new Batch("SELECT 1", 1, count), new Batch("SELECT 2", 3, 1)], result.Batches);
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData("GO")]
    [InlineData("GO\nGO\nGO")]
    [InlineData("  \n\t\r\n")]
    [InlineData("-- note\n/* note\nGO\n*/\nGO 3\n")]
    public void A_script_with_only_white_space_and_comments_has_no_Batch(string script)
    {
        var result = Splitter.Split(script);

        Assert.Empty(result.Batches);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void A_dropped_Batch_gets_no_Batch_number()
    {
        var script = "GO\nSELECT 1\nGO\n-- note\nGO 3\n/* note */\nGO\nSELECT 2\nGO\n";

        Assert.Equal(["SELECT 1", "SELECT 2"], Texts(script));
        Assert.Equal([2, 8], Lines(script));
    }

    [Theory]
    [InlineData("GO SELECT 1", FindingKind.StatementOnGoLine)]
    [InlineData("GO SELECT 'a", FindingKind.StatementOnGoLine)]
    [InlineData("GO /* note */ SELECT 1", FindingKind.StatementOnGoLine)]
    [InlineData("GO 5 SELECT 1", FindingKind.StatementOnGoLine)]
    [InlineData("GO 5 5", FindingKind.StatementOnGoLine)]
    [InlineData("GO;", FindingKind.GoWithSemicolon)]
    [InlineData("go ; -- note", FindingKind.GoWithSemicolon)]
    [InlineData("GO 0", FindingKind.BadGoCount)]
    [InlineData("GO -1", FindingKind.BadGoCount)]
    [InlineData("GO +1", FindingKind.BadGoCount)]
    [InlineData("GO 2.5", FindingKind.BadGoCount)]
    [InlineData("GO 2147483648", FindingKind.BadGoCount)]
    [InlineData("GO 99999999999999999999 -- note", FindingKind.BadGoCount)]
    public void A_bad_GO_line_gives_an_error_finding_with_its_line_and_is_not_SQL(string goLine, FindingKind kind)
    {
        var result = Splitter.Split($"SELECT 1\n{goLine}\nSELECT 2");

        var finding = Assert.Single(result.Findings);
        Assert.Equal((kind, 2, false), (finding.Kind, finding.Line, finding.IsWarning));
        Assert.NotEmpty(finding.Message);
        Assert.Equal(["SELECT 1", "SELECT 2"], result.Batches.Select(batch => batch.Text));
        Assert.Equal([1, 3], result.Batches.Select(batch => batch.Line));
    }

    [Fact]
    public void A_block_comment_that_starts_on_a_GO_line_and_ends_later_gives_an_error_finding()
    {
        var result = Splitter.Split("SELECT 1\nGO 2 /* a /* b */\nGO\n*/\nGO\nSELECT 2");

        var finding = Assert.Single(result.Findings);
        Assert.Equal((FindingKind.BlockCommentOnGoLine, 2, false), (finding.Kind, finding.Line, finding.IsWarning));
        Assert.Equal("SELECT 1", result.Batches[0].Text);
        Assert.Equal(new Batch("SELECT 2", 6, 1), result.Batches[^1]);
    }

    [Theory]
    [InlineData(":r file.sql")]
    [InlineData(":setvar Name value")]
    [InlineData(":connect server")]
    [InlineData(":on error exit")]
    [InlineData(":out file.txt")]
    [InlineData(":error file.txt")]
    [InlineData(":perftrace file.txt")]
    [InlineData(":quit")]
    [InlineData(":exit")]
    [InlineData(":exit(SELECT 1)")]
    [InlineData(":ed")]
    [InlineData(":list")]
    [InlineData(":listvar")]
    [InlineData(":reset")]
    [InlineData(":xml on")]
    [InlineData(":help")]
    [InlineData(":serverlist")]
    [InlineData("!!dir")]
    [InlineData("!! dir")]
    [InlineData("  \t:R file.sql")]
    [InlineData(":SETVAR Name 'it /* [")]
    public void A_SQLCMD_command_line_gives_an_error_finding_with_its_line(string line)
    {
        var result = Splitter.Split($"SELECT 1\n{line}\nSELECT 2");

        var finding = Assert.Single(result.Findings);
        Assert.Equal((FindingKind.SqlcmdCommand, 2, false), (finding.Kind, finding.Line, finding.IsWarning));
        Assert.NotEmpty(finding.Message);
    }

    [Theory]
    [InlineData("SELECT '\n:r file.sql\n'")]
    [InlineData("SELECT [\n!!dir\n]")]
    [InlineData("/*\n:r file.sql\n*/ SELECT 1")]
    [InlineData("-- :r file.sql")]
    [InlineData("/* note */ :r file.sql")]
    [InlineData("SELECT 1 :r file.sql")]
    [InlineData(":rx file.sql")]
    [InlineData(":other")]
    [InlineData("SELECT *\nFROM\n::fn_helpcollations()")]
    [InlineData("SELECT 1\n! !dir")]
    public void A_line_that_is_not_a_SQLCMD_command_line_gives_no_finding(string script)
    {
        Assert.Empty(Splitter.Split(script).Findings);
    }

    [Theory]
    [InlineData("SELECT 'a\nb")]
    [InlineData("SELECT 'it''s")]
    [InlineData("SELECT [a\nb")]
    [InlineData("SELECT [a]]")]
    [InlineData("SELECT \"a\nb")]
    [InlineData("/* a\nb")]
    [InlineData("/* /* a */\n")]
    [InlineData("GO /* a")]
    public void A_construct_still_open_at_the_end_gives_an_error_finding_with_its_start_line(string open)
    {
        var result = Splitter.Split($"SELECT 1\n{open}");

        var finding = Assert.Single(result.Findings);
        Assert.Equal((FindingKind.OpenConstruct, 2, false), (finding.Kind, finding.Line, finding.IsWarning));
        Assert.NotEmpty(finding.Message);
    }

    [Fact]
    public void A_block_comment_that_starts_on_a_GO_line_and_never_ends_gives_two_findings()
    {
        var result = Splitter.Split("SELECT 1\nGO /* a\nb");

        Assert.Equal(
            [(FindingKind.BlockCommentOnGoLine, 2), (FindingKind.OpenConstruct, 2)],
            result.Findings.Select(finding => (finding.Kind, finding.Line)));
    }

    [Theory]
    [InlineData("SET PARSEONLY ON")]
    [InlineData("set parseonly off")]
    [InlineData("SET PARSEONLY;")]
    [InlineData("SET/**/PARSEONLY ON")]
    [InlineData("SET QUOTED_IDENTIFIER,PARSEONLY ON")]
    public void A_PARSEONLY_token_gives_an_error_finding_with_its_line(string statement)
    {
        var result = Splitter.Split($"SELECT 1\n{statement}");

        var finding = Assert.Single(result.Findings);
        Assert.Equal((FindingKind.ParseOnly, 2, false), (finding.Kind, finding.Line, finding.IsWarning));
        Assert.Equal("SET PARSEONLY is not permitted in a Script", finding.Message);
    }

    [Fact]
    public void Each_PARSEONLY_token_gives_one_finding()
    {
        var result = Splitter.Split("SET PARSEONLY ON\nGO\nSET\nPARSEONLY OFF");

        Assert.Equal([1, 4], result.Findings.Select(finding => finding.Line));
    }

    [Theory]
    [InlineData("SELECT 'SET PARSEONLY ON'")]
    [InlineData("SELECT [PARSEONLY]")]
    [InlineData("SELECT \"PARSEONLY\"")]
    [InlineData("-- SET PARSEONLY ON")]
    [InlineData("/* SET PARSEONLY ON */ SELECT 1")]
    [InlineData("SELECT PARSEONLY2")]
    [InlineData("SELECT MYPARSEONLY")]
    [InlineData("SELECT PARSEONLY_X")]
    [InlineData("SELECT @PARSEONLY")]
    [InlineData("SELECT #PARSEONLY")]
    [InlineData("SELECT PARSEONLY$")]
    public void PARSEONLY_that_is_not_a_token_in_code_gives_no_finding(string script)
    {
        Assert.Empty(Splitter.Split(script).Findings);
    }

    [Theory]
    [InlineData("SELECT * FROM $(Name)")]
    [InlineData("SELECT '$(Name)'")]
    [InlineData("SELECT [$(Name)]")]
    [InlineData("SELECT \"$(Name)\"")]
    [InlineData("SELECT Table$(Name)")]
    [InlineData("SELECT $($(Name))")]
    public void A_variable_outside_a_comment_gives_a_warning_finding_and_stays_in_the_Batch(string statement)
    {
        var result = Splitter.Split($"SELECT 1\n{statement}");

        var finding = Assert.Single(result.Findings);
        Assert.Equal((FindingKind.Variable, 2, true), (finding.Kind, finding.Line, finding.IsWarning));
        Assert.Equal("Script contains $(Name); v1 does not substitute variables", finding.Message);
        Assert.Equal([$"SELECT 1\n{statement}"], result.Batches.Select(batch => batch.Text));
    }

    [Fact]
    public void A_Script_gets_one_variable_finding_with_the_first_line()
    {
        var result = Splitter.Split("SELECT 1\nGO\nSELECT $(A)\nGO\nSELECT $(B)");

        Assert.Equal([3], result.Findings.Select(finding => finding.Line));
    }

    [Theory]
    [InlineData("-- $(Name)")]
    [InlineData("/* $(Name) */ SELECT 1")]
    [InlineData("SELECT $Name")]
    [InlineData("SELECT $()")]
    [InlineData("SELECT $(a b)")]
    [InlineData("SELECT $(Name")]
    [InlineData("SELECT $ (Name)")]
    public void Text_that_is_not_a_variable_outside_a_comment_gives_no_finding(string script)
    {
        Assert.Empty(Splitter.Split(script).Findings);
    }
}
