using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The command-line options. <c>--data-folder &lt;path&gt;</c> keeps the tool's data in another folder.</summary>
public sealed record AppOptions(string DataFolder)
{
    public static AppOptions Parse(string[] args)
    {
        var at = Array.IndexOf(args, "--data-folder");
        return new(at >= 0 && at + 1 < args.Length ? Path.GetFullPath(args[at + 1]) : ScriptRunner.DefaultDataFolder);
    }

    /// <summary>The window title. It shows the data folder when it is not the default.</summary>
    public string WindowTitle => DataFolder == ScriptRunner.DefaultDataFolder ? "SQL Script Runner" : $"SQL Script Runner · {DataFolder}";
}
