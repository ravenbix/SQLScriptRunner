using System;
using System.Collections.Generic;
using System.Globalization;

namespace SQLScriptRunner.Engine;

/// <summary>One Batch: its text, the 1-based file line where it starts and its <c>GO n</c> count.</summary>
public sealed record Batch(string Text, int Line, int Count);

public enum FindingKind
{
    StatementOnGoLine,
    GoWithSemicolon,
    BadGoCount,
    BlockCommentOnGoLine,
    SqlcmdCommand,
    OpenConstruct,
    ParseOnly,
    Variable,
}

/// <summary>A result of a Splitter scan, with its file line. Validate shows it as a Validate error or a Validate warning.</summary>
public sealed record Finding(FindingKind Kind, int Line, string Message)
{
    public bool IsWarning => Kind == FindingKind.Variable;
}

public sealed record SplitResult(IReadOnlyList<Batch> Batches, IReadOnlyList<Finding> Findings);

public static class Splitter
{
    private enum State { Code, String, BracketIdentifier, QuotedIdentifier, LineComment, BlockComment }

    /// <summary>Splits the decoded text of a Script into Batches. Lines count by LF only, as on the server.</summary>
    public static SplitResult Split(string text)
    {
        var batches = new List<Batch>();
        var findings = new List<Finding>();
        var state = State.Code;
        var depth = 0;
        var line = 1;
        var batchStart = 0;
        var batchLine = 1;
        var hasContent = false;
        var lineStart = true;
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n')
            {
                line++;
                i++;
                if (state == State.LineComment) state = State.Code;
                lineStart = state == State.Code;
                continue;
            }

            if (lineStart)
            {
                lineStart = false;
                var first = SkipWhiteSpace(i);
                if (IsGo(first))
                {
                    var count = ReadGoTail(first + 2, out var end);
                    EndBatch(i, count);
                    batchStart = Math.Min(end + 1, text.Length);
                    batchLine = line + 1;
                    i = end;
                    continue;
                }
            }

            switch (state)
            {
                case State.Code:
                    if (At(i, "--")) { state = State.LineComment; i += 2; }
                    else if (At(i, "/*")) { state = State.BlockComment; depth = 1; i += 2; }
                    else
                    {
                        if (c == '\'') state = State.String;
                        else if (c == '[') state = State.BracketIdentifier;
                        else if (c == '"') state = State.QuotedIdentifier;
                        if (!char.IsWhiteSpace(c)) hasContent = true;
                        i++;
                    }
                    break;
                // A doubled quote closes the construct and opens it again: no escape state.
                case State.String:
                    if (c == '\'') state = State.Code;
                    i++;
                    break;
                case State.BracketIdentifier:
                    if (At(i, "]]")) i++;
                    else if (c == ']') state = State.Code;
                    i++;
                    break;
                case State.QuotedIdentifier:
                    if (c == '"') state = State.Code;
                    i++;
                    break;
                case State.LineComment:
                    i++;
                    break;
                case State.BlockComment:
                    if (At(i, "/*")) { depth++; i += 2; }
                    else if (At(i, "*/")) { if (--depth == 0) state = State.Code; i += 2; }
                    else i++;
                    break;
            }
        }

        EndBatch(text.Length, 1);
        return new SplitResult(batches, findings);

        bool At(int index, string token) => string.CompareOrdinal(text, index, token, 0, token.Length) == 0;

        int SkipWhiteSpace(int index)
        {
            while (index < text.Length && text[index] != '\n' && char.IsWhiteSpace(text[index])) index++;
            return index;
        }

        int LineEnd(int index)
        {
            var end = text.IndexOf('\n', index);
            return end < 0 ? text.Length : end;
        }

        bool IsGo(int index)
        {
            if (index + 2 > text.Length || !text.AsSpan(index, 2).Equals("GO", StringComparison.OrdinalIgnoreCase))
                return false;
            var after = index + 2;
            return after == text.Length || char.IsWhiteSpace(text[after]) || text[after] == ';' || At(after, "--") || At(after, "/*");
        }

        // Reads the rest of a GO line: an optional count, then comments only. Sets end to the LF or the end of the text.
        // A bad GO line gives one finding and still ends the Batch: it never goes to the server as SQL.
        int ReadGoTail(int index, out int end)
        {
            var count = 1;
            var hasCount = false;
            while (true)
            {
                index = SkipWhiteSpace(index);
                if (index == text.Length || text[index] == '\n' || At(index, "--")) break;
                if (At(index, "/*"))
                {
                    var commentDepth = 1;
                    index += 2;
                    while (commentDepth > 0 && index < text.Length && text[index] != '\n')
                    {
                        if (At(index, "/*")) { commentDepth++; index += 2; }
                        else if (At(index, "*/")) { commentDepth--; index += 2; }
                        else index++;
                    }
                    if (commentDepth > 0)
                    {
                        if (index < text.Length)
                            findings.Add(new Finding(FindingKind.BlockCommentOnGoLine, line, "A block comment starts on a GO line and ends on a later line"));
                        state = State.BlockComment;
                        depth = commentDepth;
                        break;
                    }
                    continue;
                }

                var tokenEnd = index;
                while (tokenEnd < text.Length && !char.IsWhiteSpace(text[tokenEnd]) && !At(tokenEnd, "--") && !At(tokenEnd, "/*"))
                    tokenEnd++;
                var token = text.AsSpan(index, tokenEnd - index);
                if (!hasCount && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= 1)
                {
                    count = parsed;
                    hasCount = true;
                    index = tokenEnd;
                    continue;
                }

                if (token[0] == ';')
                    findings.Add(new Finding(FindingKind.GoWithSemicolon, line, "GO; is not permitted: remove the semicolon"));
                else if (!hasCount && (char.IsAsciiDigit(token[0]) || token[0] is '+' or '-'))
                    findings.Add(new Finding(FindingKind.BadGoCount, line, $"Bad GO count '{token}': the count must be an integer from 1 to 2147483647"));
                else
                    findings.Add(new Finding(FindingKind.StatementOnGoLine, line, "A statement is on a GO line"));
                break;
            }

            end = LineEnd(index);
            return count;
        }

        void EndBatch(int end, int count)
        {
            if (hasContent) batches.Add(new Batch(text[batchStart..end].TrimEnd(), batchLine, count));
            hasContent = false;
        }
    }
}
