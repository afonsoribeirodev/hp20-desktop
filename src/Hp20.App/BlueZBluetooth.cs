using Hp20.Core;
using Tmds.DBus;
using static Hp20.App.Text;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(Connection.DynamicAssemblyName)]

namespace Hp20.App;

[DBusInterface("org.freedesktop.DBus.ObjectManager")]
internal interface IObjectManager : IDBusObject
{
    Task<IDictionary<ObjectPath, IDictionary<string, IDictionary<string, object>>>> GetManagedObjectsAsync();
}

[DBusInterface("org.bluez.Adapter1")]
internal interface IAdapter1 : IDBusObject
{
    Task StartDiscoveryAsync();
    Task StopDiscoveryAsync();
    Task SetDiscoveryFilterAsync(IDictionary<string, object> properties);
}

[DBusInterface("org.bluez.Device1")]
internal interface IDevice1 : IDBusObject
{
    Task ConnectAsync();
    Task DisconnectAsync();
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

[DBusInterface("org.bluez.GattCharacteristic1")]
internal interface IGattCharacteristic1 : IDBusObject
{
    Task WriteValueAsync(byte[] value, IDictionary<string, object> options);
    Task StartNotifyAsync();
    Task StopNotifyAsync();
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

/// <summary>Bluetooth LE on Linux, through the BlueZ service on the system D-Bus.</summary>
internal sealed class BlueZBluetooth : IBluetooth
{
    private const string Service = "org.bluez";
    private const string AdapterInterface = "org.bluez.Adapter1";
    private const string DeviceInterface = "org.bluez.Device1";
    private const string CharacteristicInterface = "org.bluez.GattCharacteristic1";

    private static T1 Proxy<T1>(ObjectPath path) => Connection.System.CreateProxy<T1>(Service, path);

    private static async Task<IDictionary<ObjectPath, IDictionary<string, IDictionary<string, object>>>> ObjectsAsync()
    {
        try
        {
            return await Proxy<IObjectManager>("/").GetManagedObjectsAsync();
        }
        catch (Exception e) when (e is ConnectException or DBusException)
        {
            throw new Hp20Exception(T("The Bluetooth service (BlueZ) is not running: ",
                "O serviço de Bluetooth (BlueZ) não está a correr: ") + e.Message);
        }
    }

    public async Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken cancel)
    {
        var adapters = (await ObjectsAsync()).Where(o => o.Value.ContainsKey(AdapterInterface)).ToList();
        if (adapters.Count == 0)
            throw new Hp20Exception(T("No Bluetooth adapter found.", "Não encontrei nenhum adaptador Bluetooth."));
        var powered = adapters.Where(o => Get(o.Value[AdapterInterface], "Powered", false)).ToList();
        if (powered.Count == 0)
            throw new Hp20Exception(T("Bluetooth is turned off.", "O Bluetooth está desligado."));

        var path = powered[0].Key;
        var adapter = Proxy<IAdapter1>(path);
        await adapter.SetDiscoveryFilterAsync(new Dictionary<string, object> { ["Transport"] = "le" });
        await adapter.StartDiscoveryAsync();
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                foreach (var (device, interfaces) in await ObjectsAsync())
                {
                    // BlueZ also remembers old devices. Only those in range have a signal level.
                    if (interfaces.TryGetValue(DeviceInterface, out var p) &&
                        device.ToString().StartsWith(path + "/") &&
                        (p.ContainsKey("RSSI") || Get(p, "Connected", false)) &&
                        Get(p, "Name", "") is { Length: > 0 } name)
                        found(new DiscoveredDevice(device.ToString(), name,
                            p.TryGetValue("RSSI", out var rssi) ? (short)rssi : null));
                }
                await Task.Delay(1000, cancel);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { await adapter.StopDiscoveryAsync(); }
            catch (DBusException) { }
        }
    }

    public async Task<ITransport> ConnectAsync(DiscoveredDevice device, CancellationToken cancel)
    {
        var link = new Link(device.Id);
        try
        {
            await link.OpenAsync(cancel);
            return link;
        }
        catch
        {
            await link.DisposeAsync();
            throw;
        }
    }

    private static TValue Get<TValue>(IDictionary<string, object> properties, string name, TValue fallback) =>
        properties.TryGetValue(name, out var value) && value is TValue typed ? typed : fallback;

    private sealed class Link(string path) : ITransport
    {
        private readonly IDevice1 _device = Proxy<IDevice1>(path);
        private readonly List<IDisposable> _watches = [];
        private IGattCharacteristic1? _write;
        private IGattCharacteristic1? _notify;
        private string _writeType = "request";

        public event Action<byte[]>? Received;
        public event Action? Disconnected;

        public async Task OpenAsync(CancellationToken cancel)
        {
            await _device.ConnectAsync().WaitAsync(cancel);

            IDictionary<ObjectPath, IDictionary<string, IDictionary<string, object>>> objects;
            while (true)
            {
                objects = await ObjectsAsync();
                if (objects.TryGetValue(path, out var self) &&
                    Get(self[DeviceInterface], "ServicesResolved", false))
                    break;
                await Task.Delay(200, cancel);
            }

            var all = new List<GattInfo<(ObjectPath Path, string[] Flags)>>();
            foreach (var (item, interfaces) in objects)
            {
                if (!item.ToString().StartsWith(path + "/") ||
                    !interfaces.TryGetValue(CharacteristicInterface, out var p))
                    continue;
                var flags = Get(p, "Flags", Array.Empty<string>());
                var service = Get(p, "Service", new ObjectPath("/"));
                var uuid = objects.TryGetValue(service, out var s) && s.TryGetValue("org.bluez.GattService1", out var sp)
                    ? Guid.Parse(Get(sp, "UUID", Guid.Empty.ToString())) : Guid.Empty;
                all.Add(new((item, flags), uuid, flags.Contains("read"),
                    flags.Contains("write") || flags.Contains("write-without-response"),
                    flags.Contains("notify") || flags.Contains("indicate")));
            }
            var (write, notify) = GattChannel.Pick(all);
            _writeType = write.Flags.Contains("write") ? "request" : "command";
            _write = Proxy<IGattCharacteristic1>(write.Path);
            _notify = Proxy<IGattCharacteristic1>(notify.Path);

            _watches.Add(await _notify.WatchPropertiesAsync(changes =>
            {
                foreach (var (name, value) in changes.Changed)
                    if (name == "Value" && value is byte[] bytes)
                        Received?.Invoke(bytes);
            }));
            _watches.Add(await _device.WatchPropertiesAsync(changes =>
            {
                foreach (var (name, value) in changes.Changed)
                    if (name == "Connected" && value is false)
                        Disconnected?.Invoke();
            }));
            await _notify.StartNotifyAsync().WaitAsync(cancel);
        }

        public Task WriteAsync(byte[] packet) =>
            _write!.WriteValueAsync(packet, new Dictionary<string, object> { ["type"] = _writeType });

        public async ValueTask DisposeAsync()
        {
            foreach (var watch in _watches)
                watch.Dispose();
            try { await _device.DisconnectAsync(); }
            catch (DBusException) { }
        }
    }
}
