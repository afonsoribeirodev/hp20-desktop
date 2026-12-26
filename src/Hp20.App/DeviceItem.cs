using System.ComponentModel;
using Hp20.Core;

namespace Hp20.App;

/// <summary>One line in the list of devices.</summary>
public sealed class DeviceItem(DiscoveredDevice device) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public DiscoveredDevice Device { get; private set; } = device;
    public string Name => Device.Name;
    public string Signal => Device.Rssi is { } rssi ? $"{rssi} dBm" : "";
    public bool IsHp20 => Name.Contains("HP20", StringComparison.OrdinalIgnoreCase);
    public bool Seen { get; set; } = true;

    public void Update(DiscoveredDevice device)
    {
        Seen = true;
        if (device == Device)
            return;
        Device = device;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Signal)));
    }
}
