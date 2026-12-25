using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Hp20.App;
using Hp20.Core;
using Xunit;

namespace Hp20.Tests;

/// <summary>Uses the real window, without a screen, against the simulated HP20.</summary>
public sealed class WindowTests : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(WindowTests));

    private readonly string _folder = Directory.CreateTempSubdirectory("hp20-").FullName;
    private string SettingsPath => Path.Combine(_folder, "settings.json");

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>()
        .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public void Dispose() => Directory.Delete(_folder, true);

    private Task Run(Func<MainWindow, Task> test, IBluetooth? bluetooth = null) => Session.Dispatch(async () =>
    {
        var window = new MainWindow(bluetooth ?? new SimulatedBluetooth(), SettingsPath);
        window.Show();
        await Until(() => window.DeviceList.SelectedItem != null);
        Click(window.ConnectButton);
        await Until(() => window.VersionValue.Text != "-");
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

    private static async Task Until(Func<bool> condition, int seconds = 15)
    {
        for (var end = DateTime.Now.AddSeconds(seconds); !condition();)
        {
            Assert.True(DateTime.Now < end, "timed out");
            await Task.Delay(30);
        }
    }

    private static async Task<Dialog> NextDialog(Window window)
    {
        await Until(() => window.OwnedWindows.Count > 0);
        return (Dialog)window.OwnedWindows[0];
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
        await Until(() => window.TargetValue.Text == "150 °C");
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
        Assert.Equal("100 °C", window.TargetValue.Text);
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

    [Fact]
    public Task Saved_profiles_can_be_loaded_and_deleted() => Run(async window =>
    {
        ShowSettings(window);
        window.SoakTemperature.Value = 172;
        Click(window.SaveProfile);
        var dialog = await NextDialog(window);
        dialog.Answer.Text = " Leaded ";
        Capture(dialog, "dialog");
        Click(dialog.Accept);
        await Until(() => window.ProfileList.SelectedItem as string == "Leaded");
        Assert.Equal(172, AppSettings.Load(SettingsPath).Profiles["Leaded"].Stages[1].Temperature);

        window.SoakTemperature.Value = 160;
        window.ProfileList.SelectedItem = null;
        window.ProfileList.SelectedItem = "Leaded";
        Assert.Equal(172, window.SoakTemperature.Value);

        Click(window.DeleteProfile);
        Click((await NextDialog(window)).Cancel);
        await Until(() => window.OwnedWindows.Count == 0);
        Assert.NotEmpty(AppSettings.Load(SettingsPath).Profiles);
        Click(window.DeleteProfile);
        Click((await NextDialog(window)).Accept);
        await Until(() => window.ProfileList.ItemCount == 0);
        Assert.Empty(AppSettings.Load(SettingsPath).Profiles);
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
    public Task Disconnecting_clears_the_readings_and_stays_disconnected() => Run(async window =>
    {
        Click(window.ConnectButton);
        await Until(() => window.TemperatureValue.Text == "--");
        await Task.Delay(500);
        Assert.False(window.Preset1.IsEnabled);
        Assert.False(window.AlertBar.IsVisible);
        Assert.True(window.ScanButton.IsEnabled);
    });

    [Fact]
    public Task The_light_theme_draws_too() => Run(async window =>
    {
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        await Task.Delay(1500);
        Capture(window, "light");
    });
}
