using System.Buffers.Binary;
using System.Text;

namespace Hp20.Core;

/// <summary>Request/response client for the HP20. Safe to call from several tasks at once.</summary>
public sealed class Hp20Client : IAsyncDisposable
{
    public const ushort Hp20Id = 521;
    private const ushort BroadcastId = 0xFFFF;
    private const int PacketSize = 20;
    private const byte LiveTargetIndex = 4;

    private readonly ITransport _transport;
    private readonly FrameParser _parser = new(Frame.FromDevice);
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Lock _pendingLock = new();
    private (byte Function, TaskCompletionSource<Frame> Reply)? _pending;
    private volatile bool _closed;

    public event Action? Disconnected;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);

    public Hp20Client(ITransport transport)
    {
        _transport = transport;
        _transport.Received += OnReceived;
        _transport.Disconnected += OnDisconnected;
    }

    /// <summary>Asks the device what it is. Must succeed before anything else is sent.</summary>
    public async Task IdentifyAsync()
    {
        var data = await RequestAsync(BroadcastId, Function.Register, []);
        Payload.Require(data, 2);
        var id = Payload.U16(data, 0);
        if (id != Hp20Id)
            throw new Hp20Exception($"This is not an HP20 (device type {id}).");
    }

    public async Task<Status> GetStatusAsync() => Status.Parse(await RequestAsync(Function.Status));

    public async Task<DeviceVersion> GetVersionAsync() => DeviceVersion.Parse(await RequestAsync(Function.Version));

    public async Task<int[]> GetPresetsAsync()
    {
        var data = await RequestAsync(Function.GetPresetTemperatures);
        Payload.Require(data, 8);
        return [.. Enumerable.Range(0, 4).Select(i => Payload.U16(data, i * 2))];
    }

    public Task SelectPresetAsync(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, 3);
        return RequestAsync(Function.SelectPreset, (byte)index);
    }

    public Task SetPresetAsync(int index, int temperature, bool fahrenheit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, 3);
        return WriteTemperatureAsync((byte)index, temperature, fahrenheit);
    }

    /// <summary>Changes the current target without touching the saved presets.</summary>
    public Task SetTargetAsync(int temperature, bool fahrenheit) =>
        WriteTemperatureAsync(LiveTargetIndex, temperature, fahrenheit);

    public async Task<ReflowProfile> GetReflowAsync() => ReflowProfile.Parse(await RequestAsync(Function.GetReflow));

    public Task SetReflowAsync(ReflowProfile profile, bool fahrenheit)
    {
        for (var i = 0; i < 4; i++)
        {
            Check(profile.Stages[i].Temperature, Limits.ReflowTemperature(i, fahrenheit));
            Check(profile.Stages[i].Seconds, Limits.ReflowSeconds(i));
        }
        return RequestAsync(Function.SetReflow, profile.ToBytes());
    }

    public async Task<string> GetNameAsync()
    {
        var data = await RequestAsync(Function.GetName);
        var end = Array.IndexOf(data, (byte)0);
        return Encoding.ASCII.GetString(data, 0, end < 0 ? data.Length : end);
    }

    public Task SetNameAsync(string name)
    {
        if (name.Length is 0 or > Limits.NameLength || name.Any(c => c is < ' ' or > '~'))
            throw new ArgumentException($"The name must have 1 to {Limits.NameLength} ASCII characters.");
        var data = new byte[20];
        Encoding.ASCII.GetBytes(name, data);
        return RequestAsync(Function.SetName, data);
    }

    public async ValueTask DisposeAsync()
    {
        _transport.Received -= OnReceived;
        _transport.Disconnected -= OnDisconnected;
        FailPending();
        await _transport.DisposeAsync();
    }

    private Task WriteTemperatureAsync(byte index, int temperature, bool fahrenheit)
    {
        Check(temperature, Limits.Temperature(fahrenheit));
        var data = new byte[3];
        data[0] = index;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), (ushort)temperature);
        return RequestAsync(Function.SetPresetTemperature, data);
    }

    private static void Check(int value, Range range)
    {
        if (!range.Contains(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Allowed range is {range}.");
    }

    private Task<byte[]> RequestAsync(Function function, params byte[] data) => RequestAsync(Hp20Id, function, data);

    private async Task<byte[]> RequestAsync(ushort device, Function function, byte[] data)
    {
        await _busy.WaitAsync();
        try
        {
            var reply = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pendingLock)
            {
                if (_closed)
                    throw new Hp20Exception("Disconnected.");
                _pending = ((byte)function, reply);
            }
            foreach (var packet in new Frame(Frame.FromHost, device, (byte)function, data).ToBytes().Chunk(PacketSize))
                await _transport.WriteAsync(packet);
            return (await reply.Task.WaitAsync(Timeout)).Data;
        }
        finally
        {
            lock (_pendingLock)
                _pending = null;
            _busy.Release();
        }
    }

    private void OnReceived(byte[] packet)
    {
        foreach (var frame in _parser.Add(packet))
        {
            lock (_pendingLock)
            {
                if (_pending is { } pending && pending.Function == frame.Function)
                    pending.Reply.TrySetResult(frame);
            }
        }
    }

    private void OnDisconnected()
    {
        FailPending();
        Disconnected?.Invoke();
    }

    private void FailPending()
    {
        lock (_pendingLock)
        {
            _closed = true;
            _pending?.Reply.TrySetException(new Hp20Exception("Disconnected."));
        }
    }
}
