using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace SqlScriptRunner.App;

/// <summary>
/// One instance of the app for each user and data folder (US-7), so one window never marks another window's Scripts as interrupted.
/// The instance holds a lock file in the data folder; the operating system releases it when the process ends, also after a crash.
/// A second launch asks the first, over a named pipe that only the same user can open, to bring its window to the front.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly FileStream lockFile;
    private readonly string pipeName;
    private readonly Action activate;
    private readonly CancellationTokenSource stop = new();

    private SingleInstance(FileStream lockFile, string pipeName, Action activate)
    {
        (this.lockFile, this.pipeName, this.activate) = (lockFile, pipeName, activate);
        _ = ListenAsync(); // listens before Start returns: the first wait is asynchronous
    }

    /// <summary>
    /// Takes the data folder for this instance, and calls <paramref name="activate"/>, from any thread, each time another launch with the
    /// same data folder starts. Returns null when another instance holds the data folder; that instance was asked to come to the front.
    /// </summary>
    public static SingleInstance? Start(string dataFolder, Action activate)
    {
        Directory.CreateDirectory(dataFolder);
        var pipeName = PipeName(dataFolder);
        try
        {
            // FileShare.None is a lock that other processes see: a sharing mode on Windows, flock on macOS and Linux.
            var lockFile = new FileStream(Path.Combine(dataFolder, "SqlScriptRunner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None);
            return new SingleInstance(lockFile, pipeName, activate);
        }
        catch (IOException)
        {
            BringToFront(pipeName);
            return null;
        }
    }

    private static void BringToFront(string pipeName)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(TimeSpan.FromSeconds(3)); // the first instance can still be starting
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // The window does not come to the front; this launch still exits.
        }
    }

    private async Task ListenAsync()
    {
        while (true)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // The name is taken: a second launch cannot bring this window to the front, but it still does not start.
            }
            await using (server)
            {
                try
                {
                    await server.WaitForConnectionAsync(stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    continue; // a launch that left before it was served
                }
            }
            activate();
        }
    }

    /// <summary>Unique for each user and data folder, and short: on macOS and Linux it names a socket file, whose path is limited.</summary>
    private static string PipeName(string dataFolder)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder));
        if (!OperatingSystem.IsLinux()) folder = folder.ToUpperInvariant(); // Windows and macOS paths ignore case by default
        return "SqlScriptRunner-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "\n" + folder)))[..16];
    }

    public void Dispose()
    {
        stop.Cancel();
        lockFile.Dispose();
    }
}
