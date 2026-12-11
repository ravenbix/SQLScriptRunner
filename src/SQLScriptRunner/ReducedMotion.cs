using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SQLScriptRunner;

/// <summary>Avalonia has no API for the reduced motion setting of the OS. This class asks each OS.</summary>
internal static class ReducedMotion
{
    // shortcut: read one time at the start; subscribe to the OS change events if users ask for it
    public static bool OsAsks()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var animations, 0) && !animations;

            if (OperatingSystem.IsMacOS())
            {
                var workspace = objc_msgSend(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
                return objc_msgSend_bool(workspace, sel_registerName("accessibilityDisplayShouldReduceMotion"));
            }

            if (OperatingSystem.IsLinux())
            {
                using var gsettings = Process.Start(new ProcessStartInfo("gsettings", "get org.gnome.desktop.interface enable-animations")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                });
                return gsettings is not null
                    && gsettings.WaitForExit(1000)
                    && gsettings.StandardOutput.ReadToEnd().Trim() == "false";
            }
        }
        catch (Exception)
        {
            // No answer from the OS: the spinner turns.
        }

        return false;
    }

    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC)]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(ObjC)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjC)]
    private static extern IntPtr objc_msgSend(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool objc_msgSend_bool(IntPtr receiver, IntPtr selector);
}
