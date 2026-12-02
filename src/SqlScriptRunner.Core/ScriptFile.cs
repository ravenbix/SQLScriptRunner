using System.Text;
using System.Text.RegularExpressions;

namespace SqlScriptRunner.Core;

/// <summary>One batch of a Script. StartLine is the 1-based line in the file where its text starts.</summary>
public sealed record Batch(int Number, int StartLine, string Sql, int Count = 1)
{
    /// <summary>
    /// The batch error with where it happened. The line is in the file when the error names no procedure or names the
    /// object that the batch creates or alters. Otherwise it is in the named object, or in dynamic SQL when it is past
    /// the end of the batch.
    /// </summary>
    public string ErrorText(BatchFailure error)
    {
        var line = Math.Max(error.Line, 1);
        if (error.Procedure is { Length: > 0 } procedure && !ScriptFile.SameObject(procedure, ScriptFile.CreatedObject(Sql)))
            return $"Batch {Number}, in `{procedure}`, line {line}: {error.Message}";
        // shortcut: dynamic SQL whose error line falls inside the batch shows a wrong file line (US-8); map lines into dynamic SQL if users report it.
        if (line > ScriptFile.LineCount(Sql)) return $"Batch {Number}, line {line} (inside dynamic SQL): {error.Message}";
        return $"Line {StartLine + line - 1} (batch {Number}): {error.Message}";
    }
}

/// <summary>Reads Script files and splits them into batches.</summary>
public static partial class ScriptFile
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static ScriptFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// Reads a Script file. A BOM decides the encoding (UTF-8, UTF-16 or UTF-32). Without one, strict UTF-8, else the
    /// system ANSI code page on Windows and Windows-1252 on macOS and Linux.
    /// </summary>
    public static async Task<string> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        Encoding? bom = bytes switch
        {
            [0xEF, 0xBB, 0xBF, ..] => Encoding.UTF8,
            [0xFF, 0xFE, 0x00, 0x00, ..] => Encoding.UTF32, // before UTF-16 LE, which starts the same
            [0x00, 0x00, 0xFE, 0xFF, ..] => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
            [0xFF, 0xFE, ..] => Encoding.Unicode,
            [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode,
            _ => null,
        };
        if (bom is not null) return bom.GetString(bytes, bom.Preamble.Length, bytes.Length - bom.Preamble.Length);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // With the code pages provider, code page 0 is the system ANSI code page on Windows, whatever the culture.
            return Encoding.GetEncoding(OperatingSystem.IsWindows() ? 0 : 1252).GetString(bytes);
        }
    }

    /// <summary>Splits a Script on lines that hold only GO or GO n. Batches with only whitespace are dropped.</summary>
    /// <exception cref="NotSupportedException">
    /// A line starts with a SQLCMD command, such as :setvar, :r or !!, or code uses a SQLCMD variable such as $(Env).
    /// </exception>
    public static IReadOnlyList<Batch> Split(string text)
    {
        var batches = new List<Batch>();
        if (SqlcmdRegex().IsMatch(Code(text, keepNames: true))) throw new NotSupportedException("SQLCMD syntax isn't supported");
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

    /// <summary>The 1-based line in the batch where it uses PARSEONLY outside comments, strings and quoted names; else null.</summary>
    internal static int? ParseOnlyLine(string sql) =>
        ParseOnlyRegex().Match(Code(sql)) is { Success: true } match ? sql[..match.Index].Count(c => c == '\n') + 1 : null;

    /// <summary>The number of lines in the text. A line break at the end starts no new line.</summary>
    internal static int LineCount(string text) => LineRegex().Count(text);

    /// <summary>
    /// The name, without its schema or quotes, of the procedure, function, trigger or view that the batch creates or
    /// alters, or null when it creates none.
    /// </summary>
    internal static string? CreatedObject(string sql) =>
        CreateRegex().Match(Code(sql)) is { Success: true } create && NameRegex().Match(sql, create.Index + create.Length) is { Success: true } name
            ? Unquote(name.Groups[1].Value)
            : null;

    /// <summary>Whether two object names are the same when their schemas are left out. SQL Server names ignore case.</summary>
    internal static bool SameObject(string name, string? other) =>
        other is not null && string.Equals(Unquote(name.Split('.')[^1]), Unquote(other.Split('.')[^1]), StringComparison.OrdinalIgnoreCase);

    private static string Unquote(string name) => name.Trim().Trim('[', ']', '"');

    /// <summary>
    /// The text with every character inside a comment, a string or a quoted identifier replaced by a space, line breaks
    /// kept. It has the same length as the text, so positions and lines match. With <paramref name="keepNames"/>, a [quoted name]
    /// keeps its characters: it is neither a string nor a comment, so SQLCMD replaces a variable in it.
    /// </summary>
    private static string Code(string text, bool keepNames = false)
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
            var keep = keepNames && closingQuote == ']';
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
            if (!keep) for (var j = 0; j < masked; j++) code[i + j] = ' ';
            i += masked - 1;
        }
        return code.ToString();
    }

    [GeneratedRegex(@"\bparseonly\b", RegexOptions.IgnoreCase)]
    private static partial Regex ParseOnlyRegex();

    [GeneratedRegex(@"[^\n]*\n|[^\n]+$")]
    private static partial Regex LineRegex();

    [GeneratedRegex(@"^\s*GO(?:\s+([1-9][0-9]{0,8}))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex GoRegex();

    // T-SQL never starts a line with ":word" or "!!", so such a line is a SQLCMD command. $(name) is a SQLCMD variable.
    [GeneratedRegex(@"^[ \t]*(:[a-z]|!!)|\$\(\w+\)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex SqlcmdRegex();

    [GeneratedRegex(@"\b(?:create(?:\s+or\s+alter)?|alter)\s+(?:proc|procedure|function|trigger|view)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreateRegex();

    // A name with optional schema parts, each plain, [bracketed] or "quoted". Group 1 is the last part.
    [GeneratedRegex(@"\G\s*(?:(?:\[(?:[^\]]|\]\])*\]|""(?:[^""]|"""")*""|[^\s.\[\]""(;]+)\s*\.\s*)*(\[(?:[^\]]|\]\])*\]|""(?:[^""]|"""")*""|[^\s.\[\]""(;]+)")]
    private static partial Regex NameRegex();
}
