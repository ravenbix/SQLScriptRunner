using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class ScriptFileReaderTests : IDisposable
{
    private const int Windows1252 = 1252;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-reader-");

    public void Dispose() => _folder.Delete(recursive: true);

    private ScriptText Read(byte[] bytes, int fallbackCodePage = Windows1252)
    {
        var path = Path.Combine(_folder.FullName, "script.sql");
        File.WriteAllBytes(path, bytes);
        return ScriptFileReader.Read(path, fallbackCodePage);
    }

    private static byte[] Bytes(params int[] values) => values.Select(value => (byte)value).ToArray();

    [Fact]
    public void A_file_with_no_BOM_is_read_as_UTF8()
    {
        // "é" is C3 A9 in UTF-8.
        var script = Read(Bytes('S', 0xC3, 0xA9));

        Assert.Equal("Sé", script.Text);
        Assert.False(script.UsedFallbackEncoding);
    }

    [Fact]
    public void A_UTF8_BOM_is_removed_from_the_text()
    {
        var script = Read(Bytes(0xEF, 0xBB, 0xBF, 'S', 0xC3, 0xA9));

        Assert.Equal("Sé", script.Text);
        Assert.False(script.UsedFallbackEncoding);
    }

    [Fact]
    public void A_UTF16_little_endian_BOM_wins()
    {
        var script = Read(Bytes(0xFF, 0xFE, 'S', 0x00, 0xE9, 0x00));

        Assert.Equal("Sé", script.Text);
        Assert.False(script.UsedFallbackEncoding);
    }

    [Fact]
    public void A_UTF16_big_endian_BOM_wins()
    {
        var script = Read(Bytes(0xFE, 0xFF, 0x00, 'S', 0x00, 0xE9));

        Assert.Equal("Sé", script.Text);
        Assert.False(script.UsedFallbackEncoding);
    }

    [Fact]
    public void A_UTF32_little_endian_BOM_wins()
    {
        var script = Read(Bytes(0xFF, 0xFE, 0x00, 0x00, 'S', 0x00, 0x00, 0x00, 0xE9, 0x00, 0x00, 0x00));

        Assert.Equal("Sé", script.Text);
        Assert.False(script.UsedFallbackEncoding);
    }

    [Fact]
    public void A_UTF32_big_endian_BOM_wins()
    {
        var script = Read(Bytes(0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 'S', 0x00, 0x00, 0x00, 0xE9));

        Assert.Equal("Sé", script.Text);
        Assert.False(script.UsedFallbackEncoding);
    }

    [Fact]
    public void Bytes_that_are_not_UTF8_are_read_with_the_fallback_encoding_and_flagged()
    {
        // In Windows-1252, E9 is "é" and 80 is the euro sign. Neither is valid UTF-8 here.
        var script = Read(Bytes('S', 0xE9, 0x80), Windows1252);

        Assert.Equal("Sé€", script.Text);
        Assert.True(script.UsedFallbackEncoding);
    }

    [Fact]
    public void The_fallback_encoding_can_be_a_code_page_other_than_Windows_1252()
    {
        // In Windows-1251 (Cyrillic), C4 is "Д".
        var script = Read(Bytes(0xC4), fallbackCodePage: 1251);

        Assert.Equal("Д", script.Text);
        Assert.True(script.UsedFallbackEncoding);
    }

    [Fact]
    public void An_empty_file_is_empty_text()
    {
        var script = Read([]);

        Assert.Equal("", script.Text);
        Assert.False(script.UsedFallbackEncoding);
    }
}
