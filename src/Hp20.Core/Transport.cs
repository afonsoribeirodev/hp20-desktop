namespace Hp20.Core;

public sealed record DiscoveredDevice(string Id, string Name, int? Rssi);

/// <summary>Finds devices and opens connections. One implementation per platform.</summary>
public interface IBluetooth
{
    /// <summary>Scans until cancelled. The callback may run on any thread and repeat a device.</summary>
    Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken cancel);

    Task<ITransport> ConnectAsync(DiscoveredDevice device, CancellationToken cancel);
}

/// <summary>Raw byte link to a connected device.</summary>
public interface ITransport : IAsyncDisposable
{
    event Action<byte[]>? Received;
    event Action? Disconnected;

    /// <summary>Writes one packet of at most 20 bytes.</summary>
    Task WriteAsync(byte[] packet);
}

/// <summary>What a GATT characteristic can do, reduced to what matters for picking the data channel.</summary>
public sealed record GattInfo<T>(T Item, Guid Service, bool Read, bool Write, bool Notify);

public static class GattChannel
{
    private static bool IsStandard(Guid id) =>
        id.ToString() is var s && s.StartsWith("000018") && s.EndsWith("-0000-1000-8000-00805f9b34fb");

    /// <summary>
    /// Picks the characteristics to talk through. The vendor app does not look for a fixed UUID: it takes
    /// one that can read, write and notify, or else a separate pair. Standard services such as
    /// Generic Access (0x18xx) are ignored so that the device name is never written to by accident.
    /// </summary>
    public static (T Write, T Notify) Pick<T>(IEnumerable<GattInfo<T>> all)
    {
        var usable = all.Where(c => !IsStandard(c.Service)).ToList();
        if (usable.Find(c => c.Read && c.Write && c.Notify) is { } single)
            return (single.Item, single.Item);
        foreach (var service in usable.GroupBy(c => c.Service))
        {
            var notify = service.FirstOrDefault(c => c.Notify);
            var write = service.FirstOrDefault(c => c.Write && c != notify) ?? service.FirstOrDefault(c => c.Write);
            if (notify != null && write != null)
                return (write.Item, notify.Item);
        }
        throw new Hp20Exception("This device has no usable data channel. Is it an HP20?");
    }
}
