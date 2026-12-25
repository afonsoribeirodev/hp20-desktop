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

        IBluetooth bluetooth = args.Contains("--demo")
            ? new SimulatedBluetooth()
#if WINDOWS_BLE
            : new WindowsBluetooth();
#else
            : new BlueZBluetooth();
#endif
        new MainWindow(bluetooth).ShowAll();
        Gtk.Application.Run();
    }
}
