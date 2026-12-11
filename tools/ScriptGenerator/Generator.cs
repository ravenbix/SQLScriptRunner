using System;
using System.IO;
using System.Text;

namespace ScriptGenerator;

public static class Generator
{
    private const int ScriptsPerFolder = 100;

    public static int Run(string[] args, TextWriter error)
    {
        var count = 0;
        var depth = 0;
        var failEvery = 0;
        var slowEvery = 0;
        var valid = args.Length >= 3 && args.Length % 2 == 1
            && int.TryParse(args[1], out count) && count >= 1
            && int.TryParse(args[2], out depth) && depth >= 0;
        for (var i = 3; valid && i < args.Length; i += 2)
        {
            valid = int.TryParse(args[i + 1], out var every) && every >= 1;
            switch (args[i])
            {
                case "--fail-every": failEvery = every; break;
                case "--slow-every": slowEvery = every; break;
                default: valid = false; break;
            }
        }

        if (!valid)
        {
            error.WriteLine(
                "Usage: ScriptGenerator <output-folder> <script-count> <folder-depth> [--fail-every N] [--slow-every N]");
            error.WriteLine("  --fail-every N  Each Nth Script fails with error 50000.");
            error.WriteLine("  --slow-every N  Each Nth Script waits 5 seconds.");
            return 1;
        }

        var width = Math.Max(5, count.ToString().Length);
        for (var number = 1; number <= count; number++)
        {
            var folder = Path.Combine(args[0], FolderOf((number - 1) / ScriptsPerFolder, depth));
            Directory.CreateDirectory(folder);
            var name = number.ToString().PadLeft(width, '0');
            File.WriteAllText(
                Path.Combine(folder, name + ".sql"),
                ScriptText(
                    name,
                    count,
                    fail: failEvery > 0 && number % failEvery == 0,
                    slow: slowEvery > 0 && number % slowEvery == 0),
                new UTF8Encoding(false));
        }

        return 0;
    }

    // The last segments count in base 10. The first segment takes the rest, so each group has its own folder.
    private static string FolderOf(int group, int depth)
    {
        var segments = new string[depth];
        for (var level = depth - 1; level >= 0; level--)
        {
            segments[level] = "folder_" + (level == 0 ? group : group % 10).ToString("D2");
            group /= 10;
        }

        return Path.Combine(segments);
    }

    private static string ScriptText(string name, int count, bool fail, bool slow)
    {
        var text = new StringBuilder();
        text.Append($"-- Script {name} of {count}. ScriptGenerator made it. It changes nothing in the database.\n");
        text.Append("SET NOCOUNT ON;\n");
        text.Append($"PRINT N'Script {name}: Batch 1';\n");
        text.Append("GO\n");
        text.Append("DECLARE @numbers TABLE (n int NOT NULL);\n");
        text.Append("INSERT INTO @numbers (n) VALUES (1), (2), (3);\n");
        text.Append("DECLARE @sum int = (SELECT SUM(n) FROM @numbers);\n");
        text.Append($"PRINT N'Script {name}: Batch 2, sum ' + CAST(@sum AS nvarchar(10));\n");
        text.Append("GO\n");
        if (slow)
        {
            text.Append("WAITFOR DELAY '00:00:05';\n");
            text.Append("GO\n");
        }

        if (fail)
        {
            text.Append($"THROW 50000, N'Script {name}: failure on purpose.', 1;\n");
            text.Append("GO\n");
        }

        return text.ToString();
    }
}
