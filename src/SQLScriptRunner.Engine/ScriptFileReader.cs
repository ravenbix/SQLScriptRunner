using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SQLScriptRunner.Engine;

/// <summary>The text of a Script file. <see cref="UsedFallbackEncoding"/> is true when the bytes had no BOM and were not valid UTF-8.</summary>
public sealed record ScriptText(string Text, bool UsedFallbackEncoding);

public static class ScriptFileReader
{
    // UTF-32 LE comes before UTF-16 LE: its BOM starts with the UTF-16 LE BOM.
    private static readonly (byte[] Bom, Encoding Encoding)[] Boms =
    [
        ([0xEF, 0xBB, 0xBF], new UTF8Encoding()),
        ([0xFF, 0xFE, 0x00, 0x00], new UTF32Encoding(bigEndian: false, byteOrderMark: true)),
        ([0x00, 0x00, 0xFE, 0xFF], new UTF32Encoding(bigEndian: true, byteOrderMark: true)),
        ([0xFF, 0xFE], new UnicodeEncoding(bigEndian: false, byteOrderMark: true)),
        ([0xFE, 0xFF], new UnicodeEncoding(bigEndian: true, byteOrderMark: true)),
    ];

    private static readonly Encoding StrictUtf8 =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The Windows code pages (1252 and the others) are not built in on macOS and Linux.
    static ScriptFileReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        FallbackEncodings = [.. Encoding.GetEncodings().Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The names of all code pages that .NET supplies, in name order. A Job stores one as its fallback encoding.</summary>
    public static IReadOnlyList<string> FallbackEncodings { get; }

    /// <summary>The code page of a fallback encoding of <see cref="FallbackEncodings"/>.</summary>
    public static int CodePage(string fallbackEncoding) => Encoding.GetEncoding(fallbackEncoding).CodePage;

    /// <summary>Reads a Script file: a BOM wins, then strict UTF-8, then the fallback code page of the Job.</summary>
    public static ScriptText Read(string path, int fallbackCodePage) =>
        Decode(File.ReadAllBytes(path), fallbackCodePage);

    /// <summary>Decodes the bytes of a Script file. Use it when the caller also needs the bytes, for the hash.</summary>
    public static ScriptText Decode(byte[] bytes, int fallbackCodePage)
    {
        foreach (var (bom, encoding) in Boms)
        {
            if (bytes.AsSpan().StartsWith(bom))
            {
                return new ScriptText(encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length), false);
            }
        }

        try
        {
            return new ScriptText(StrictUtf8.GetString(bytes), false);
        }
        catch (DecoderFallbackException)
        {
            return new ScriptText(Encoding.GetEncoding(fallbackCodePage).GetString(bytes), true);
        }
    }
}
