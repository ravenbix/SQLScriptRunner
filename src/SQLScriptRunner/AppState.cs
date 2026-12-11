using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SQLScriptRunner;

/// <summary>The app state file: UI state only, one JSON file for each machine. Never a value that changes what a Run does.</summary>
public sealed class AppState
{
    public string? LastWorkspacePath { get; set; }

    public double LeftListWidth { get; set; } = 248;

    /// <summary>System, Light or Dark. System follows the OS.</summary>
    public string? Theme { get; set; }

    /// <summary>The "Do not warn again" list of the storage warning: full paths of Workspace files.</summary>
    public List<string> NoStorageWarningPaths { get; set => field = value ?? []; } = [];

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SQLScriptRunner", "state.json");

    /// <summary>A missing or damaged file gives the defaults.</summary>
    public static AppState Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<AppState>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // UI state only: the app works without it.
        }
    }
}
