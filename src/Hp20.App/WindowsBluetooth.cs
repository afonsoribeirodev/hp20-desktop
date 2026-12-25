using System.Runtime.InteropServices.WindowsRuntime;
using Hp20.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using static Hp20.App.Text;

namespace Hp20.App;

internal sealed class WindowsBluetooth : IBluetooth
{
    public async Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken cancel)
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is not { IsLowEnergySupported: true })
            throw new Hp20Exception(T("No Bluetooth LE adapter found.", "Não encontrei nenhum adaptador Bluetooth LE."));
        if (await adapter.GetRadioAsync() is { State: not Windows.Devices.Radios.RadioState.On })
            throw new Hp20Exception(T("Bluetooth is turned off.", "O Bluetooth está desligado."));

        var stopped = new TaskCompletionSource();
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Advertisement.LocalName))
                found(new DiscoveredDevice($"{e.BluetoothAddress:X12}/{(int)e.BluetoothAddressType}",
                    e.Advertisement.LocalName, e.RawSignalStrengthInDBm));
        };
        watcher.Stopped += (_, e) =>
        {
            if (e.Error == BluetoothError.Success)
                stopped.TrySetResult();
            else
                stopped.TrySetException(new Hp20Exception(T("Scan failed: ", "A procura falhou: ") + e.Error));
        };
        watcher.Start();
        await using var _ = cancel.Register(watcher.Stop);
        await stopped.Task;
    }

    public async Task<ITransport> ConnectAsync(DiscoveredDevice device, CancellationToken cancel)
    {
        var id = device.Id.Split('/');
        var le = await BluetoothLEDevice.FromBluetoothAddressAsync(
            Convert.ToUInt64(id[0], 16), (BluetoothAddressType)int.Parse(id[1])).AsTask(cancel)
            ?? throw new Hp20Exception(T("Device not found.", "Dispositivo não encontrado."));
        var transport = new Link(le);
        try
        {
            await transport.OpenAsync(cancel);
            return transport;
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }

    private sealed class Link(BluetoothLEDevice device) : ITransport
    {
        private readonly List<GattDeviceService> _services = [];
        private GattCharacteristic? _write;
        private GattCharacteristic? _notify;

        public event Action<byte[]>? Received;
        public event Action? Disconnected;

        public async Task OpenAsync(CancellationToken cancel)
        {
            var services = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(cancel);
            Check(services.Status);
            _services.AddRange(services.Services);

            var all = new List<GattInfo<GattCharacteristic>>();
            foreach (var service in _services)
            {
                var result = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(cancel);
                // Windows denies access to some system services; those are never the one we want.
                if (result.Status != GattCommunicationStatus.Success)
                    continue;
                all.AddRange(result.Characteristics.Select(c => new GattInfo<GattCharacteristic>(c, service.Uuid,
                    Has(c, GattCharacteristicProperties.Read),
                    Has(c, GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse),
                    Has(c, GattCharacteristicProperties.Notify | GattCharacteristicProperties.Indicate))));
            }
            (_write, _notify) = GattChannel.Pick(all);

            _notify.ValueChanged += OnValueChanged;
            Check(await _notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                Has(_notify, GattCharacteristicProperties.Notify)
                    ? GattClientCharacteristicConfigurationDescriptorValue.Notify
                    : GattClientCharacteristicConfigurationDescriptorValue.Indicate).AsTask(cancel));
            device.ConnectionStatusChanged += OnStatusChanged;
        }

        public async Task WriteAsync(byte[] packet) =>
            Check(await _write!.WriteValueAsync(packet.AsBuffer(),
                Has(_write, GattCharacteristicProperties.Write)
                    ? GattWriteOption.WriteWithResponse
                    : GattWriteOption.WriteWithoutResponse));

        public ValueTask DisposeAsync()
        {
            device.ConnectionStatusChanged -= OnStatusChanged;
            if (_notify != null)
                _notify.ValueChanged -= OnValueChanged;
            // Windows only drops the connection once every service and the device are disposed.
            foreach (var service in _services)
                service.Dispose();
            device.Dispose();
            return ValueTask.CompletedTask;
        }

        private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs e) =>
            Received?.Invoke(e.CharacteristicValue.ToArray());

        private void OnStatusChanged(BluetoothLEDevice sender, object args)
        {
            if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                Disconnected?.Invoke();
        }

        private static bool Has(GattCharacteristic c, GattCharacteristicProperties any) =>
            (c.CharacteristicProperties & any) != 0;

        private static void Check(GattCommunicationStatus status)
        {
            if (status != GattCommunicationStatus.Success)
                throw new Hp20Exception(T("Bluetooth error: ", "Erro de Bluetooth: ") + status);
        }
    }
}
