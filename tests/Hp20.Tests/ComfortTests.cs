using Hp20.Core;
using Xunit;

namespace Hp20.Tests;

public class ComfortTests
{
    private static Status At(int temperature, int target, Mode mode = Mode.ConstantTemperature) =>
        new(temperature, 100, 20, 50, target, 0, mode, 0, 0, false, false, false);

    [Fact]
    public void Alarm_fires_once_when_the_target_is_reached()
    {
        var alarm = new TargetAlarm();
        Assert.Equal([false, false, true, false, false],
            new[] { 25, 97, 98, 95, 100 }.Select(t => alarm.Update(At(t, 100))));
        Assert.False(alarm.Update(At(100, 150)));
        Assert.True(alarm.Update(At(150, 150)));
    }

    [Fact]
    public void Alarm_is_silent_when_cooling_down_or_in_reflow()
    {
        var alarm = new TargetAlarm();
        Assert.False(alarm.Update(At(200, 100)));
        Assert.False(alarm.Update(At(100, 100)));
        Assert.False(alarm.Update(At(25, 150, Mode.Reflow)));
        Assert.False(alarm.Update(At(150, 150, Mode.Reflow)));
    }

    [Fact]
    public void Settings_survive_a_round_trip_and_convert_units()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "sub", "settings.json");
        var settings = new AppSettings { LastDevice = "x" };
        settings.Profiles["Paste A"] = new(false, [new(150, 90), new(200, 90), new(245, 60), new(50, 300)]);
        settings.Save(path);
        var loaded = AppSettings.Load(path);
        Assert.Equal("x", loaded.LastDevice);
        Assert.Equal(new ReflowProfile(new(302, 90), new(392, 90), new(473, 60), new(122, 300)),
            loaded.Profiles["Paste A"].In(true));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("""{ "Profiles": { "a": { "Stages": [] } } }""")]
    public void Damaged_settings_are_set_aside(string content)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "settings.json");
        File.WriteAllText(path, content);
        Assert.Empty(AppSettings.Load(path).Profiles);
        Assert.Equal(content, File.ReadAllText(path + ".bad"));
    }
}
