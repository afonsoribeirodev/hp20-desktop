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
}
