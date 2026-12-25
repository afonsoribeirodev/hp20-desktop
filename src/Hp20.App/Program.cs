using Avalonia;

namespace Hp20.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // The name and shape of this method are what the Avalonia designer looks for.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
