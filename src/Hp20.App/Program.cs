using Hp20.Core;

namespace Hp20.App;

internal static class Program
{
#if WINDOWS_BLE
    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);
#endif

    [STAThread]
    private static void Main(string[] args)
    {
#if WINDOWS_BLE
        SetDllDirectory(Path.Combine(AppContext.BaseDirectory, "gtk", "bin"));
#endif
        Gtk.Application.Init();
        GLib.ExceptionManager.UnhandledException += e =>
        {
            Console.Error.WriteLine(e.ExceptionObject);
            e.ExitApplication = false;
        };

        // --demo-drop also loses the connection after 12 seconds.
        var drop = args.Contains("--demo-drop");
        var demo = drop || args.Contains("--demo");
        IBluetooth bluetooth = demo
            ? new SimulatedBluetooth { DropAfter = drop ? TimeSpan.FromSeconds(12) : null }
#if WINDOWS_BLE
            : new WindowsBluetooth();
#else
            : new BlueZBluetooth();
#endif
        new MainWindow(bluetooth, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "hp20-desktop", demo ? "settings-demo.json" : "settings.json")).ShowAll();
        Gtk.Application.Run();
    }
}
