using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Hp20.App;
using Hp20.Core;
using Xunit;

namespace Hp20.Tests;

/// <summary>Uses the real window, without a screen, against the simulated HP20.</summary>
public sealed class WindowTests
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(WindowTests));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>()
        .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private Task Run(Func<MainWindow, Task> test, IBluetooth? bluetooth = null, bool connect = true) => Session.Dispatch(async () =>
    {
        var window = new MainWindow(bluetooth ?? new SimulatedBluetooth());
        window.Show();
        if (connect)
        {
            await Until(() => Devices(window).Length == 1);
            Click(Devices(window)[0]);
            await Until(() => window.VersionValue.Text != "-");
        }
        await test(window);
        window.Close();
        await Until(() => !window.IsVisible);
        return true;
    }, CancellationToken.None);

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled && button.IsEffectivelyVisible, $"{button.Name} cannot be clicked");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static Button[] Devices(MainWindow window)
    {
        window.UpdateLayout();
        return [.. window.DeviceList.GetVisualDescendants().OfType<Button>()];
    }

    private static string[] Names(MainWindow window) =>
        [.. Devices(window).Select(b => ((DeviceItem)b.DataContext!).Name)];

    private static async Task Until(Func<bool> condition, int seconds = 15)
    {
        for (var end = DateTime.Now.AddSeconds(seconds); !condition();)
        {
            Assert.True(DateTime.Now < end, "timed out");
            await Task.Delay(30);
        }
    }

    /// <summary>Set HP20_SCREENSHOTS to a folder to look at the window.</summary>
    private static void Capture(Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("HP20_SCREENSHOTS") is { Length: > 0 } folder)
            frame.Save(Path.Combine(folder, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static void ShowSettings(MainWindow window)
    {
        window.Tabs.SelectedIndex = 1;
        window.UpdateLayout();
    }

    [Fact]
    public Task Selecting_a_preset_changes_the_target() => Run(async window =>
    {
        Click(window.Preset2);
        await Until(() => window.TargetValue.Text == " / 150 °C");
        Assert.Equal(150, window.CurrentTarget.Value);
        Assert.False(window.Preset4.IsVisible);
        Capture(window, "monitor");
    });

    [Fact]
    public Task An_empty_target_is_not_sent() => Run(async window =>
    {
        window.CurrentTarget.Value = null;
        Click(window.SetTarget);
        await Task.Delay(700);
        Assert.Equal(" / 100 °C", window.TargetValue.Text);
    });

    [Fact]
    public Task Writing_a_preset_updates_its_button() => Run(async window =>
    {
        ShowSettings(window);
        window.PresetValue3.Value = 215;
        Click(window.PresetWrite3);
        await Until(() => window.Preset3.Content as string == "T3\n215 °C");
        Capture(window, "settings");
    });

    [Fact]
    public Task Writing_and_reading_the_reflow_profile_and_name() => Run(async window =>
    {
        ShowSettings(window);
        window.SoakTemperature.Value = 171;
        var before = window.Message.Text;
        Click(window.WriteReflow);
        await Until(() => window.Message.Text != before);
        window.SoakTemperature.Value = 160;
        Click(window.ReadReflow);
        await Until(() => window.SoakTemperature.Value == 171);

        before = window.Message.Text;
        window.DeviceName.Text = "Plate";
        Click(window.WriteName);
        await Until(() => window.Message.Text != before);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_target_warning_is_optional(bool enabled) => Run(async window =>
    {
        Assert.False(window.WarnAtTarget.IsChecked);
        window.WarnAtTarget.IsChecked = enabled;
        window.CurrentTarget.Value = 45;
        Click(window.SetTarget);
        await Until(() => window.TargetValue.Text == " / 45 °C");
        await Until(() => window.TemperatureValue.Text is "44" or "45");
        await Task.Delay(700);
        Assert.Equal(enabled, window.AlertBar.IsVisible);
    });

    [Fact]
    public Task Losing_the_connection_warns_and_reconnects() => Run(async window =>
    {
        await Until(() => window.AlertBar.IsVisible);
        Assert.Equal("--", window.TemperatureValue.Text);
        Capture(window, "lost");
        await Until(() => window.TemperatureValue.Text != "--");
        Assert.False(window.AlertBar.IsVisible);
    }, new SimulatedBluetooth { DropAfter = TimeSpan.FromSeconds(4) });

    [Fact]
    public Task Disconnecting_goes_back_to_the_list_and_stays_there() => Run(async window =>
    {
        Click(window.DisconnectButton);
        await Until(() => Devices(window).Length == 1);
        await Task.Delay(1000);
        Assert.True(window.SearchPanel.IsVisible);
        Assert.False(window.DevicePanel.IsVisible);
        Assert.False(window.AlertBar.IsVisible);
        Click(Devices(window)[0]);
        await Until(() => window.DevicePanel.IsVisible && window.TemperatureValue.Text != "--");
    });

    [Fact]
    public Task Clearing_the_chart_starts_it_again() => Run(async window =>
    {
        await Until(() => window.Chart.History.Samples.Count > 2);
        Click(window.ClearChart);
        Assert.Empty(window.Chart.History.Samples);
        Assert.False(window.ClearChart.IsEnabled);
        await Until(() => window.ClearChart.IsEnabled);
    });

    private sealed class FakeBluetooth(params string[] names) : IBluetooth
    {
        public string? Error { get; set; }

        public async Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken cancel)
        {
            if (Error != null)
                throw new Hp20Exception(Error);
            foreach (var name in names)
                found(new DiscoveredDevice(name, name, -60));
            await Task.Delay(Timeout.Infinite, cancel).ContinueWith(_ => { }, TaskScheduler.Default);
        }

        public Task<ITransport> ConnectAsync(DiscoveredDevice device, CancellationToken cancel) =>
            device.Name == "TV" ? throw new Hp20Exception("not an HP20") : Task.FromResult<ITransport>(new SimulatedHp20());
    }

    [Fact]
    public Task Only_the_HP20s_are_listed() => Run(async window =>
    {
        await Until(() => Devices(window).Length > 0);
        Assert.Equal(["HP20", "HP20-2"], Names(window));
        Capture(window, "search");
        await Task.Delay(6500);
        Assert.Equal(["HP20", "HP20-2"], Names(window));
    }, new FakeBluetooth("TV", "HP20", "Phone", "HP20-2"), false);

    [Fact]
    public Task Other_devices_are_listed_when_there_is_no_HP20() => Run(async window =>
    {
        await Task.Delay(1500);
        Assert.Empty(Names(window));
        await Until(() => Devices(window).Length == 2);
        Capture(window, "others");

        Click(Devices(window)[0]);
        await Until(() => window.Message.Text?.Contains("not an HP20") == true);
        Assert.True(window.SearchPanel.IsVisible);
        await Until(() => Devices(window).Length == 2);
        Click(Devices(window)[1]);
        await Until(() => window.ConnectedName.Text == "Plate" && window.DevicePanel.IsVisible);
    }, new FakeBluetooth("TV", "Plate"), false);

    [Fact]
    public Task The_search_goes_on_once_Bluetooth_is_turned_on()
    {
        var bluetooth = new FakeBluetooth("HP20") { Error = "Bluetooth is off" };
        return Run(async window =>
        {
            await Until(() => window.SearchHint.Text == "Bluetooth is off");
            bluetooth.Error = null;
            await Until(() => Devices(window).Length == 1);
            Assert.False(window.SearchHint.IsVisible);
        }, bluetooth, false);
    }

    [Fact]
    public Task The_light_theme_draws_too() => Run(async window =>
    {
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        await Task.Delay(1500);
        Capture(window, "light");
    });
}
