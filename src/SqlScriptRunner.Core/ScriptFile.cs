using System.Text;
using System.Text.RegularExpressions;

namespace SqlScriptRunner.Core;

/// <summary>One batch of a Script. StartLine is the 1-based line in the file where its text starts.</summary>
public sealed record Batch(int Number, int StartLine, string Sql, int Count = 1)
{
    /// <summary>The batch error with where it happened, in the file or in another object.</summary>
    public string ErrorText(BatchFailure error) =>
        $"Line {StartLine + Math.Max(error.Line, 1) - 1} (batch {Number}): {error.Message}";
}

/// <summary>Reads Script files and splits them into batches.</summary>
public static partial class ScriptFile
{
    public static Task<string> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        File.ReadAllTextAsync(path, cancellationToken);

    /// <summary>Splits a Script on lines that hold only GO or GO n. Batches with only whitespace are dropped.</summary>
    public static IReadOnlyList<Batch> Split(string text)
    {
        var batches = new List<Batch>();
        var code = Code(text);
        var start = 0;
        var startLine = 1;
        var lineNumber = 0;

        void Add(int end, int count = 1)
        {
            var sql = text[start..end];
            if (!string.IsNullOrWhiteSpace(sql)) batches.Add(new Batch(batches.Count + 1, startLine, sql, count));
        }

        foreach (Match line in LineRegex().Matches(code))
        {
            lineNumber++;
            if (GoRegex().Match(line.Value) is not { Success: true } go) continue;
            Add(line.Index, go.Groups[1].Success ? int.Parse(go.Groups[1].Value) : 1);
            start = line.Index + line.Length;
            startLine = lineNumber + 1;
        }
        Add(text.Length);
        return batches;
    }

    /// <summary>
    /// The text with every character inside a comment, a string or a quoted identifier replaced by a space, line breaks
    /// kept. It has the same length as the text, so positions and lines match.
    /// </summary>
    private static string Code(string text)
    {
        var code = new StringBuilder(text);
        var commentDepth = 0; // block comments nest
        var inLineComment = false;
        var closingQuote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            var masked = 1;
            if (c is '\n' or '\r')
            {
                inLineComment = false;
                continue;
            }
            if (inLineComment) { }
            else if (closingQuote != '\0')
            {
                if (c == closingQuote)
                {
                    if (next == closingQuote) masked = 2; // a doubled quote is an escaped quote
                    else closingQuote = '\0';
                }
            }
            else if (c == '/' && next == '*') { commentDepth++; masked = 2; }
            else if (commentDepth > 0) { if (c == '*' && next == '/') { commentDepth--; masked = 2; } }
            else if (c == '-' && next == '-') inLineComment = true;
            else if (c is '\'' or '"') closingQuote = c;
            else if (c == '[') closingQuote = ']';
            else continue;
            for (var j = 0; j < masked; j++) code[i + j] = ' ';
            i += masked - 1;
        }
        return code.ToString();
    }

    [GeneratedRegex(@"[^\n]*\n|[^\n]+$")]
    private static partial Regex LineRegex();

    [GeneratedRegex(@"^\s*GO(?:\s+([1-9][0-9]{0,8}))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex GoRegex();
}
