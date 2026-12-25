using System.Buffers.Binary;

namespace Hp20.Core;

/// <summary>Screen shown on the HP20, which is also its working mode.</summary>
public enum Mode
{
    Home = 0,
    Reflow = 1,
    ConstantTemperature = 2,
    Settings = 3,
    Repair = 4,
}

public sealed record DeviceVersion(byte Boot, byte App, byte Hardware)
{
    public static DeviceVersion Parse(byte[] data)
    {
        Payload.Require(data, 3);
        return new(data[0], data[1], data[2]);
    }

    public static string Format(byte version) => $"V{version / 10}.{version % 10}";
}

public sealed record Status(
    int Temperature, int SupplyPower, double InputVoltage, int HeatingPower,
    int TargetTemperature, int Stage, Mode Mode,
    int Minutes, int Seconds, bool PlatformFault, bool FanOn, bool Fahrenheit)
{
    public string Unit => Fahrenheit ? "°F" : "°C";

    /// <summary>The target is only meaningful while the plate is in a heating mode.</summary>
    public bool HasTarget => Mode is Mode.Reflow or Mode.ConstantTemperature or Mode.Repair;

    /// <summary>The preset temperatures and the live target can be used in these modes.</summary>
    public bool HasPresets => Mode is Mode.ConstantTemperature or Mode.Repair;

    /// <summary>The device reports more than 60 seconds when its timer is off.</summary>
    public string Timer => !HasTarget ? "--:--" : Seconds > 60 ? "OFF" : $"{Minutes:00}:{Seconds:00}";

    public static Status Parse(byte[] data)
    {
        Payload.Require(data, 11);
        var state = Payload.U16(data, 7);
        var state2 = Payload.U16(data, 9);
        return new Status(
            Temperature: Payload.U16(data, 0),
            SupplyPower: data[2],
            InputVoltage: BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(3)) / 10.0,
            // data[5] is the internal resistance, which the vendor app does not show either.
            HeatingPower: data[6],
            TargetTemperature: state & 0x3FF,
            Stage: (state >> 10) & 3,
            Mode: (Mode)((state >> 12) & 7),
            Seconds: state2 & 0x3F,
            Minutes: (state2 >> 6) & 0x3F,
            PlatformFault: ((state2 >> 12) & 1) != 0,
            FanOn: ((state2 >> 13) & 1) != 0,
            Fahrenheit: ((state2 >> 14) & 1) != 0);
    }
}

public readonly record struct ReflowStage(int Temperature, int Seconds);

/// <summary>Preheat, soak, reflow and cooling stages.</summary>
public sealed record ReflowProfile(ReflowStage Preheat, ReflowStage Soak, ReflowStage Reflow, ReflowStage Cooling)
{
    public IReadOnlyList<ReflowStage> Stages => [Preheat, Soak, Reflow, Cooling];

    public static ReflowProfile FromStages(IReadOnlyList<ReflowStage> s) => new(s[0], s[1], s[2], s[3]);

    public static ReflowProfile Parse(byte[] data)
    {
        Payload.Require(data, 16);
        return FromStages([.. Enumerable.Range(0, 4)
            .Select(i => new ReflowStage(Payload.U16(data, i * 4), Payload.U16(data, i * 4 + 2)))]);
    }

    public byte[] ToBytes()
    {
        var data = new byte[16];
        for (var i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 4), checked((ushort)Stages[i].Temperature));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 4 + 2), checked((ushort)Stages[i].Seconds));
        }
        return data;
    }
}

public readonly record struct Range(int Min, int Max)
{
    public bool Contains(int value) => value >= Min && value <= Max;
    public override string ToString() => $"{Min}-{Max}";
}

/// <summary>Limits enforced by the vendor app. Nothing outside them is ever sent.</summary>
public static class Limits
{
    public const int NameLength = 6;

    public static Range Temperature(bool fahrenheit) => fahrenheit ? new(104, 662) : new(40, 350);

    public static Range ReflowTemperature(int stage, bool fahrenheit) => (stage, fahrenheit) switch
    {
        (0, false) => new(120, 150),
        (0, true) => new(248, 302),
        (1, false) => new(150, 230),
        (1, true) => new(302, 446),
        (2, false) => new(230, 300),
        (2, true) => new(446, 572),
        (3, false) => new(50, 80),
        (3, true) => new(122, 176),
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    public static Range ReflowSeconds(int stage) => stage switch
    {
        0 => new(60, 300),
        1 or 2 => new(30, 300),
        3 => new(300, 480),
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };
}

internal static class Payload
{
    public static int U16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    public static void Require(byte[] data, int length)
    {
        if (data.Length < length)
            throw new Hp20Exception($"Short reply from device: {data.Length} bytes, expected {length}.");
    }
}

public class Hp20Exception(string message) : Exception(message);
