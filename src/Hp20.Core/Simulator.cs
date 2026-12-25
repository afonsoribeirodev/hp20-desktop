using System.Buffers.Binary;
using System.Text;

namespace Hp20.Core;

/// <summary>A pretend HP20 that speaks the real protocol, for development without the hardware.</summary>
public sealed class SimulatedBluetooth : IBluetooth
{
    /// <summary>Cuts the connection after this time, to try out what the app does then.</summary>
    public TimeSpan? DropAfter { get; init; }

    private bool _dropped;

    public async Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken cancel)
    {
        try
        {
            // After a cut, stay out of range for a while.
            if (_dropped)
                await Task.Delay(8000, cancel);
            found(new DiscoveredDevice("simulator", "HP20 (simulator)", -50));
            await Task.Delay(System.Threading.Timeout.Infinite, cancel);
        }
        catch (OperationCanceledException) { }
    }

    public Task<ITransport> ConnectAsync(DiscoveredDevice device, CancellationToken cancel)
    {
        var simulated = new SimulatedHp20();
        if (DropAfter is { } delay)
            _ = Task.Delay(delay, CancellationToken.None).ContinueWith(_ =>
            {
                _dropped = true;
                simulated.Drop();
            }, TaskScheduler.Default);
        return Task.FromResult<ITransport>(simulated);
    }
}

public sealed class SimulatedHp20 : ITransport
{
    private readonly FrameParser _parser = new(Frame.FromHost);
    private readonly int[] _presets = [100, 150, 200, 240];
    private readonly DateTime _start = DateTime.UtcNow;
    private DateTime _lastStep = DateTime.UtcNow;
    private byte[] _reflow = new ReflowProfile(new(140, 90), new(180, 90), new(245, 60), new(60, 300)).ToBytes();
    private byte[] _name = Encoding.ASCII.GetBytes("HP20\0");
    private double _temperature = 25;
    private int _target = 100;
    private int _stage;

    public event Action<byte[]>? Received;
    public event Action? Disconnected;

    public Mode Mode { get; set; } = Mode.ConstantTemperature;
    public ushort DeviceId { get; init; } = Hp20Client.Hp20Id;
    public bool Silent { get; set; }

    public Task WriteAsync(byte[] packet)
    {
        if (packet.Length > 20)
            throw new InvalidOperationException("Packet too long.");
        foreach (var frame in _parser.Add(packet))
        {
            if (Silent)
                continue;
            var reply = new Frame(Frame.FromDevice, DeviceId, frame.Function, Handle(frame)).ToBytes();
            foreach (var chunk in reply.Chunk(20))
                Received?.Invoke(chunk);
        }
        return Task.CompletedTask;
    }

    public void Drop() => Disconnected?.Invoke();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private byte[] Handle(Frame frame)
    {
        switch ((Function)frame.Function)
        {
            case Function.Register:
                return U16(DeviceId);
            case Function.Version:
                return [10, 12, 11];
            case Function.GetPresetTemperatures:
                return [.. _presets.SelectMany(U16)];
            case Function.SetPresetTemperature:
                var value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Data.AsSpan(1));
                if (frame.Data[0] < 4)
                    _presets[frame.Data[0]] = value;
                if (frame.Data[0] == 4 || frame.Data[0] == _stage)
                    _target = value;
                return [];
            case Function.SelectPreset:
                _stage = frame.Data[0];
                _target = _presets[_stage];
                return [];
            case Function.GetReflow:
                return _reflow;
            case Function.SetReflow:
                _reflow = frame.Data;
                return [];
            case Function.GetName:
                return _name;
            case Function.SetName:
                _name = frame.Data;
                return [];
            case Function.Status:
                return BuildStatus();
            default:
                return [];
        }
    }

    private byte[] BuildStatus()
    {
        var now = DateTime.UtcNow;
        var dt = Math.Min((now - _lastStep).TotalSeconds, 2);
        _lastStep = now;
        var power = Math.Clamp((_target - _temperature) * 6 + (_temperature - 25) * 0.25, 0, 100);
        _temperature += (power * 0.09 - (_temperature - 25) * 0.0225) * dt;
        var elapsed = (int)(now - _start).TotalSeconds;
        var state = _target | _stage << 10 | (int)Mode << 12;
        var state2 = elapsed % 60 | elapsed / 60 % 60 << 6;
        return [.. U16((int)_temperature), 100, .. U16(200), 0, (byte)power, .. U16(state), .. U16(state2)];
    }

    private static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];
}
