using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace SQLScriptRunner;

/// <summary>The one sound at the end of each Active Run. The UI tests use a fake.</summary>
public interface ICompletionSound
{
    /// <summary>Starts the sound and returns immediately. A failure gives no sound and no error.</summary>
    void Play();
}

/// <summary>Plays <see cref="Wav"/> with what the OS has: no package (section 12.11 of the spec).</summary>
public sealed class CompletionSound : ICompletionSound
{
    private const int Rate = 22050;

    /// <summary>
    /// A short tone that this code makes (licence CC0). It is on the pinned object heap and lives as long as the app:
    /// with SND_ASYNC, PlaySound reads it after the call returns.
    /// </summary>
    internal static readonly byte[] Wav = Tone(milliseconds: 150, frequency: 880);

    // The file is written one time for each app session. A failure here gives no sound for the session.
    private static readonly Lazy<string> CacheFile = new(() =>
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SQLScriptRunner", "run-end.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav);
        return path;
    });

    public void Play()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                PlaySound(Marshal.UnsafeAddrOfPinnedArrayElement(Wav, 0), IntPtr.Zero, SndAsync | SndNoDefault | SndMemory);
            else
                _ = Task.Run(PlayFile);
        }
        catch (Exception)
        {
            // No sound.
        }
    }

    // macOS: afplay. Ubuntu: the first player that exits with 0.
    private static void PlayFile()
    {
        try
        {
            foreach (var player in OperatingSystem.IsMacOS() ? ["afplay"] : (string[])["paplay", "pw-play", "aplay"])
            {
                try
                {
                    using var process = Process.Start(new ProcessStartInfo(player) { ArgumentList = { CacheFile.Value }, UseShellExecute = false });
                    if (process is null)
                        continue;
                    if (!process.WaitForExit(5000))
                    {
                        process.Kill();
                        continue;
                    }

                    if (process.ExitCode == 0)
                        return;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // This player is not installed: try the next one.
                }
            }
        }
        catch (Exception)
        {
            // No sound.
        }
    }

    /// <summary>16-bit mono PCM, with a 10 ms fade at each end so that the speaker does not click.</summary>
    private static byte[] Tone(int milliseconds, double frequency)
    {
        var samples = Rate * milliseconds / 1000;
        var fade = Rate / 100.0;
        var wav = GC.AllocateArray<byte>(44 + samples * 2, pinned: true);
        var span = wav.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], wav.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16); // size of the format chunk
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1); // mono
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], Rate * 2); // bytes each second
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2); // bytes each sample
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16); // bits each sample
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples * 2);
        for (var i = 0; i < samples; i++)
        {
            var level = 0.3 * Math.Min(1, Math.Min(i, samples - 1 - i) / fade);
            BinaryPrimitives.WriteInt16LittleEndian(
                span[(44 + i * 2)..], (short)(level * short.MaxValue * Math.Sin(2 * Math.PI * frequency * i / Rate)));
        }

        return wav;
    }

    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
}
