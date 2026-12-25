using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Hp20.Core;

namespace Hp20.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // --demo-drop also loses the connection after 12 seconds.
            var args = desktop.Args ?? [];
            var drop = args.Contains("--demo-drop");
            var demo = drop || args.Contains("--demo");
            IBluetooth bluetooth = demo
                ? new SimulatedBluetooth { DropAfter = drop ? TimeSpan.FromSeconds(12) : null }
#if WINDOWS_BLE
                : new WindowsBluetooth();
#else
                : new BlueZBluetooth();
#endif
            desktop.MainWindow = new MainWindow(bluetooth, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "hp20-desktop", demo ? "settings-demo.json" : "settings.json"));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
