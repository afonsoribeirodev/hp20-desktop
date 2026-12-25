using Hp20.Core;
using Xunit;

namespace Hp20.Tests;

public class ProtocolTests
{
    private static byte[] Reply(byte function, params byte[] data) =>
        new Frame(Frame.FromDevice, 521, function, data).ToBytes();

    [Fact]
    public void Status_request_matches_the_vendor_encoding()
    {
        // AF + 09 + 02 + 0A = C4, so the checksum is 3C.
        Assert.Equal([0xAF, 0x09, 0x02, 0x0A, 0x00, 0x3C],
            new Frame(Frame.FromHost, 521, 0x0A, []).ToBytes());
    }

    [Fact]
    public void Parser_joins_split_packets()
    {
        var parser = new FrameParser(Frame.FromDevice);
        var bytes = Reply(7, new byte[16]);
        Assert.Empty(parser.Add(bytes.AsSpan(0, 3)));
        Assert.Empty(parser.Add(bytes.AsSpan(3, 17)));
        Assert.Equal(16, Assert.Single(parser.Add(bytes.AsSpan(20))).Data.Length);
    }

    [Fact]
    public void Parser_skips_noise_and_bad_checksums()
    {
        var parser = new FrameParser(Frame.FromDevice);
        var bad = Reply(2, 1, 2, 3);
        bad[^1] ^= 0xFF;
        byte[] stream = [0x00, 0xDF, .. bad, .. Reply(4, 9), .. Reply(5)];
        // The stray flag may swallow bytes until enough data arrives, so finish with one more frame.
        var frames = parser.Add([.. stream, .. new byte[300]]);
        Assert.Equal([4, 5], frames.Select(f => (int)f.Function));
    }

    [Fact]
    public void Parser_drops_a_stale_partial_frame()
    {
        var parser = new FrameParser(Frame.FromDevice);
        parser.Add(Reply(7, new byte[16]).AsSpan(0, 10), 0);
        Assert.Single(parser.Add(Reply(5), System.Diagnostics.Stopwatch.Frequency));
    }

    [Fact]
    public void Status_fields_are_decoded()
    {
        // 94 degrees, 45 W supply, 19.8 V, 44 W heating, T2, target 122, constant mode, 00:56, fan on.
        var state = 122 | 1 << 10 | 2 << 12;
        var state2 = 56 | 1 << 13;
        var s = Status.Parse([94, 0, 45, 198, 0, 7, 44,
            (byte)state, (byte)(state >> 8), (byte)state2, (byte)(state2 >> 8)]);
        Assert.Equal((94, 45, 19.8, 44), (s.Temperature, s.SupplyPower, s.InputVoltage, s.HeatingPower));
        Assert.Equal((122, 1, Mode.ConstantTemperature), (s.TargetTemperature, s.Stage, s.Mode));
        Assert.Equal("00:56", s.Timer);
        Assert.True(s.FanOn);
        Assert.False(s.PlatformFault);
        Assert.False(s.Fahrenheit);
    }

    [Fact]
    public void Short_status_is_rejected() =>
        Assert.Throws<Hp20Exception>(() => Status.Parse(new byte[10]));

    [Fact]
    public void Combined_characteristic_is_preferred_and_standard_services_are_ignored()
    {
        var standard = Guid.Parse("00001800-0000-1000-8000-00805f9b34fb");
        var data = Guid.Parse("0000ffe0-0000-1000-8000-00805f9b34fb");
        GattInfo<string>[] all =
        [
            new("name", standard, true, true, true),
            new("write", data, false, true, false),
            new("both", data, true, true, true),
        ];
        Assert.Equal(("both", "both"), GattChannel.Pick(all));
        Assert.Throws<Hp20Exception>(() => GattChannel.Pick(all.Take(1)));
    }

    [Fact]
    public void Separate_characteristics_are_paired()
    {
        var data = Guid.NewGuid();
        Assert.Equal(("tx", "rx"), GattChannel.Pick<string>(
            [new("rx", data, false, false, true), new("tx", data, false, true, false)]));
    }
}
