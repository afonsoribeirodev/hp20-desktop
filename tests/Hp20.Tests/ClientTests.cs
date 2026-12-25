using Hp20.Core;
using Xunit;

namespace Hp20.Tests;

public class ClientTests
{
    private readonly SimulatedHp20 _device = new();

    private Hp20Client Client(TimeSpan? timeout = null) =>
        new(_device) { Timeout = timeout ?? TimeSpan.FromSeconds(3) };

    [Fact]
    public async Task Every_preset_is_written_to_its_own_slot()
    {
        await using var client = Client();
        for (var i = 0; i < 4; i++)
            await client.SetPresetAsync(i, 60 + i, false);
        Assert.Equal(new[] { 60, 61, 62, 63 }, await client.GetPresetsAsync());
    }

    [Fact]
    public async Task Live_target_does_not_change_presets()
    {
        await using var client = Client();
        var before = await client.GetPresetsAsync();
        await client.SetTargetAsync(222, false);
        Assert.Equal(222, (await client.GetStatusAsync()).TargetTemperature);
        Assert.Equal(before, await client.GetPresetsAsync());
    }

    [Fact]
    public async Task Reflow_profile_and_name_round_trip()
    {
        await using var client = Client();
        var profile = new ReflowProfile(new(150, 300), new(230, 300), new(300, 299), new(80, 480));
        await client.SetReflowAsync(profile, false);
        Assert.Equal(profile, await client.GetReflowAsync());
        await client.SetNameAsync("Bench");
        Assert.Equal("Bench", await client.GetNameAsync());
    }

    [Theory]
    [InlineData(39, false)]
    [InlineData(351, false)]
    [InlineData(103, true)]
    [InlineData(663, true)]
    public async Task Out_of_range_temperatures_are_never_sent(int value, bool fahrenheit)
    {
        await using var client = Client();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SetTargetAsync(value, fahrenheit));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SetPresetAsync(0, value, fahrenheit));
    }

    [Fact]
    public async Task Another_model_is_refused()
    {
        await using var client = new Hp20Client(new SimulatedHp20 { DeviceId = 519 });
        await Assert.ThrowsAsync<Hp20Exception>(client.IdentifyAsync);
    }

    [Fact]
    public async Task Timeout_does_not_block_later_requests()
    {
        await using var client = Client(TimeSpan.FromMilliseconds(50));
        _device.Silent = true;
        await Assert.ThrowsAsync<TimeoutException>(client.GetStatusAsync);
        _device.Silent = false;
        await client.GetStatusAsync();
    }

    [Fact]
    public async Task Losing_the_link_fails_the_request_in_progress()
    {
        await using var client = Client();
        _device.Silent = true;
        var request = client.GetStatusAsync();
        _device.Drop();
        await Assert.ThrowsAsync<Hp20Exception>(() => request);
        await Assert.ThrowsAsync<Hp20Exception>(client.GetStatusAsync);
    }

    [Fact]
    public async Task Concurrent_requests_do_not_mix()
    {
        await using var client = Client();
        await Task.WhenAll(Enumerable.Range(0, 50).Select(async i =>
        {
            if (i % 2 == 0) await client.GetStatusAsync();
            else Assert.Equal(4, (await client.GetPresetsAsync()).Length);
        }));
    }
}
