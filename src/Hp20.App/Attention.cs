using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;

namespace Hp20.App;

/// <summary>Sound and taskbar flash for when nobody is looking at the window. Avalonia has neither.</summary>
internal static class Attention
{
    public static async Task CallAsync(Window window, int beeps)
    {
#if WINDOWS_BLE
        if (!window.IsActive && window.TryGetPlatformHandle() is { } handle)
            FlashWindow(handle.Handle, true);
#endif
        for (; beeps > 0; beeps--)
        {
            Beep();
            await Task.Delay(600);
        }
    }

#if WINDOWS_BLE
    [System.Runtime.InteropServices.DllImport("user32")]
    private static extern bool FlashWindow(nint window, bool invert);

    [System.Runtime.InteropServices.DllImport("user32")]
    private static extern bool MessageBeep(uint type);

    private static void Beep() => MessageBeep(0x30);
#else
    // Linux has no call for this that works on every desktop, so use the first player that is installed.
    private static readonly string[][] Players =
    [
        ["canberra-gtk-play", "-i", "complete"],
        ["pw-play", "/usr/share/sounds/freedesktop/stereo/complete.oga"],
        ["paplay", "/usr/share/sounds/freedesktop/stereo/complete.oga"],
    ];

    private static void Beep()
    {
        foreach (var player in Players)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(player[0], player[1..]));
                return;
            }
            catch (Win32Exception)
            {
                // Not installed: try the next one.
            }
        }
    }
#endif
}
