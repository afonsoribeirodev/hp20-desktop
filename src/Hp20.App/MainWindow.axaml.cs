using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Hp20.Core;
using static Hp20.App.Text;

namespace Hp20.App;

public sealed partial class MainWindow : Window
{
    private static readonly string[] PresetNames = ["T1", "T2", "T3", "T4"];
    private static readonly string[] RepairNames = ["Debond", "Delam", "LAM", "Reballing"];
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.FromArgb(0x38, 0x29, 0x82, 0xE3));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xE0, 0x7A, 0x10));

    private sealed record TimeWindowItem(int Seconds, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly IBluetooth _bluetooth;
    private readonly History _history = new();
    private readonly TargetAlarm _alarm = new();
    private readonly List<DeviceItem> _found = [];
    private readonly ObservableCollection<DeviceItem> _shown = [];

    private readonly Button[] _presetButtons, _presetWrite;
    private readonly TextBlock[] _presetLabels;
    private readonly NumericUpDown[] _presetValues, _reflowTemperature, _reflowSeconds;

    private Hp20Client? _client;
    private CancellationTokenSource _search = new();
    private CancellationTokenSource? _connecting;
    private Task _searching = Task.CompletedTask;
    private string? _searchError;
    private string? _connectingTo;
    private bool _showOthers;
    private Status? _status;
    private bool _closing;
    // The HP20 whose connection was lost, to connect again as soon as it shows up.
    private string? _lostDevice;

    // Only for the XAML designer.
    public MainWindow() : this(new SimulatedBluetooth()) { }

    public MainWindow(IBluetooth bluetooth)
    {
        _bluetooth = bluetooth;
        InitializeComponent();

        _presetButtons = [Preset1, Preset2, Preset3, Preset4];
        _presetLabels = [PresetLabel1, PresetLabel2, PresetLabel3, PresetLabel4];
        _presetValues = [PresetValue1, PresetValue2, PresetValue3, PresetValue4];
        _presetWrite = [PresetWrite1, PresetWrite2, PresetWrite3, PresetWrite4];
        _reflowTemperature = [PreheatTemperature, SoakTemperature, ReflowTemperature, CoolingTemperature];
        _reflowSeconds = [PreheatSeconds, SoakSeconds, ReflowSeconds, CoolingSeconds];

        DeviceList.ItemsSource = _shown;
        DeviceName.MaxLength = Limits.NameLength;
        Chart.History = _history;
        SetRange(CurrentTarget, Limits.Temperature(false));
        for (var i = 0; i < 4; i++)
        {
            SetRange(_presetValues[i], Limits.Temperature(false));
            SetRange(_reflowTemperature[i], Limits.ReflowTemperature(i, false));
            SetRange(_reflowSeconds[i], Limits.ReflowSeconds(i));
        }

        ConnectEvents();
        ClearChart.IsEnabled = false;
        ShowStatus(null);
        UpdateSearch();
        Opened += (_, _) => StartSearch();
    }

    private void ConnectEvents()
    {
        DisconnectButton.Click += async (_, _) => await DisconnectAsync("");
        AlertClose.Click += (_, _) => HideAlert();

        for (var i = 0; i < 4; i++)
        {
            var index = i;
            _presetButtons[i].Click += async (_, _) => await SelectPresetAsync(index);
            _presetWrite[i].Click += async (_, _) => await WritePresetAsync(index);
        }
        SetTarget.Click += async (_, _) => await SendAsync(async (client, status) =>
        {
            await client.SetTargetAsync(Read(CurrentTarget), status.Fahrenheit);
            return T("Target sent.", "Alvo enviado.");
        });
        WriteName.Click += async (_, _) => await SendAsync(async (client, _) =>
        {
            await client.SetNameAsync(DeviceName.Text ?? "");
            ConnectedName.Text = DeviceName.Text;
            return T("Name written.", "Nome gravado.");
        });

        ReadReflow.Click += async (_, _) => await SendAsync(async (client, status) =>
            await LoadReflowAsync(client, status) ?? T("Reflow profile read.", "Perfil de refusão lido."));
        WriteReflow.Click += async (_, _) => await WriteReflowAsync();

        TimeWindowItem[] windows = [new(60, "1 min"), new(300, "5 min"), new(900, "15 min"), new(0, T("All", "Tudo"))];
        TimeWindow.ItemsSource = windows;
        TimeWindow.SelectedItem = windows.First(w => w.Seconds == Chart.VisibleSeconds);
        TimeWindow.SelectionChanged += (_, _) =>
        {
            if (TimeWindow.SelectedItem is TimeWindowItem window)
                Chart.VisibleSeconds = window.Seconds;
            Chart.InvalidateVisual();
        };
        ClearChart.Click += (_, _) =>
        {
            _history.Clear();
            ClearChart.IsEnabled = false;
            Chart.InvalidateVisual();
        };
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing)
            return;
        // Let go of the HP20 first: otherwise it may stay connected and refuse the phone app.
        _closing = true;
        e.Cancel = true;
        Hide();
        _connecting?.Cancel();
        await StopSearchAsync();
        while (_connectingTo != null)
            await Task.Delay(50);
        await DisconnectAsync("");
        Close();
    }

    private static void SetRange(NumericUpDown box, Core.Range range) => (box.Minimum, box.Maximum) = (range.Min, range.Max);

    /// <summary>An empty box must never turn into some default temperature.</summary>
    private static int Read(NumericUpDown box) => box.Value is { } value
        ? (int)Math.Round(value)
        : throw new Hp20Exception(T("there is an empty value.", "há um valor por preencher."));

    private void StartSearch()
    {
        _found.Clear();
        _shown.Clear();
        _showOthers = false;
        _searchError = null;
        _search = new CancellationTokenSource();
        _searching = SearchAsync(_search.Token);
        _ = ShowOthersLaterAsync(_search.Token);
        UpdateSearch();
    }

    private async Task StopSearchAsync()
    {
        _search.Cancel();
        // The adapter should be done searching before it connects, but must not hold everything up.
        await Task.WhenAny(_searching, Task.Delay(3000));
    }

    /// <summary>Searches in rounds, so that devices that went away leave the list.</summary>
    private async Task SearchAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            foreach (var item in _found)
                item.Seen = false;
            try
            {
                using var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
                round.CancelAfter(TimeSpan.FromSeconds(15));
                await _bluetooth.ScanAsync(d => Dispatcher.UIThread.Post(() => AddDevice(d, stop)), round.Token);
                _searchError = null;
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                _searchError = e.Message;
            }
            catch (Exception)
            {
                return;
            }
            if (stop.IsCancellationRequested)
                return;
            _found.RemoveAll(d => !d.Seen);
            UpdateSearch();
            await Task.Delay(1000, stop).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    private async Task ShowOthersLaterAsync(CancellationToken stop)
    {
        await Task.Delay(6000);
        if (stop.IsCancellationRequested)
            return;
        _showOthers = true;
        UpdateSearch();
    }

    private void AddDevice(DiscoveredDevice device, CancellationToken stop)
    {
        if (stop.IsCancellationRequested)
            return;
        _searchError = null;
        if (_found.Find(d => d.Device.Id == device.Id) is { } known)
            known.Update(device);
        else
            _found.Add(new DeviceItem(device));
        UpdateSearch();
        if (device.Id == _lostDevice)
            _ = ConnectAsync(device);
    }

    private void OnDeviceClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: DeviceItem item })
            return;
        _lostDevice = null;
        _ = ConnectAsync(item.Device);
    }

    /// <summary>
    /// Lists the HP20s only. The name can be changed in the device, so if none shows up the others are listed too.
    /// </summary>
    private void UpdateSearch()
    {
        var hp20 = _found.Any(d => d.IsHp20);
        var wanted = _found.Where(d => hp20 ? d.IsHp20 : _showOthers).ToList();
        foreach (var item in _shown.Except(wanted).ToList())
            _shown.Remove(item);
        foreach (var item in wanted.Except(_shown).ToList())
            _shown.Add(item);

        SearchTitle.Text = hp20 ? T("HP20s nearby", "HP20 disponíveis") : T("Devices nearby", "Dispositivos disponíveis");
        SearchHint.Text = _connectingTo != null ? T("Connecting to ", "A ligar a ") + _connectingTo + "…"
            : _searchError ?? (wanted.Count == 0
                ? T("Searching… Turn Bluetooth on in the HP20 and close the phone app.",
                    "A procurar… Liga o Bluetooth no HP20 e fecha a app do telemóvel.")
                : hp20 ? "" : T("No HP20 found. If you changed its name, it may be one of these.",
                    "Não apareceu nenhum HP20. Se lhe mudaste o nome, pode ser um destes."));
        SearchHint.IsVisible = SearchHint.Text.Length > 0;
        DeviceList.IsEnabled = _connectingTo == null;
        SearchPanel.IsVisible = _client == null;
        DevicePanel.IsVisible = _client != null;
    }

    private async Task ConnectAsync(DiscoveredDevice device)
    {
        if (_client != null || _connectingTo != null || _closing)
            return;
        _connectingTo = device.Name;
        Message.Text = "";
        UpdateSearch();
        Hp20Client? client = null;
        try
        {
            await StopSearchAsync();
            using var timeout = _connecting = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            client = new Hp20Client(await _bluetooth.ConnectAsync(device, timeout.Token));
            await client.IdentifyAsync();
            timeout.Token.ThrowIfCancellationRequested();
            var opened = client;
            client.Disconnected += () => Dispatcher.UIThread.Post(async () =>
            {
                if (_client != opened)
                    return;
                AlertLost();
                _lostDevice = device.Id;
                await DisconnectAsync(T("Connection lost. Trying to connect again.", "Perdeu-se a ligação. A tentar ligar outra vez."));
            });
            _client = client;
            _lostDevice = null;
            ConnectedName.Text = device.Name;
            HideAlert();
            _ = PollAsync(client);
        }
        catch (Exception e)
        {
            if (client != null)
                await client.DisposeAsync();
            Message.Text = T("Could not connect: ", "Não consegui ligar: ") + Describe(e);
        }
        finally
        {
            _connecting = null;
            _connectingTo = null;
        }
        if (_client == null && !_closing)
            StartSearch();
        UpdateSearch();
    }

    private async Task DisconnectAsync(string message)
    {
        if (_client is not { } client)
            return;
        _client = null;
        ShowStatus(null);
        Message.Text = message;
        try { await client.DisposeAsync(); }
        catch (Exception e) { Console.Error.WriteLine(e); }
        if (!_closing)
            StartSearch();
    }

    private async Task PollAsync(Hp20Client client)
    {
        var failures = 0;
        var infoLoaded = false;
        while (_client == client)
        {
            try
            {
                var status = await client.GetStatusAsync();
                if (_client != client)
                    return;
                if (failures >= 3)
                {
                    HideAlert();
                    Message.Text = T("The HP20 is replying again.", "O HP20 voltou a responder.");
                }
                failures = 0;

                var previous = _status;
                ShowStatus(status);
                if (previous == null || previous.Fahrenheit != status.Fahrenheit || previous.Mode != status.Mode)
                    await LoadPresetsAsync(client, status);
                if (previous == null || previous.Fahrenheit != status.Fahrenheit)
                    if (await LoadReflowAsync(client, status) is { } warning)
                        Message.Text = warning;
                if (!infoLoaded)
                {
                    DeviceName.Text = await client.GetNameAsync();
                    var v = await client.GetVersionAsync();
                    VersionValue.Text = $"App {DeviceVersion.Format(v.App)}, boot {DeviceVersion.Format(v.Boot)}, HW {DeviceVersion.Format(v.Hardware)}";
                    infoLoaded = true;
                }
            }
            catch (Exception e) when (_client == client)
            {
                Console.Error.WriteLine(e.Message);
                // Never leave an old temperature on screen as if it were current.
                if (++failures == 3)
                {
                    AlertLost();
                    ShowStatus(null);
                    Message.Text = T("The HP20 is not replying: ", "O HP20 não responde: ") + Describe(e);
                }
            }
            catch (Exception)
            {
                return;
            }
            await Task.Delay(500);
        }
    }

    private void ShowStatus(Status? s)
    {
        var targetChanged = s?.TargetTemperature != _status?.TargetTemperature;
        _status = s;
        TemperatureValue.Text = s == null ? "--" : $"{s.Temperature}";
        TargetValue.Text = s == null ? "" : s.HasTarget ? $" / {s.TargetTemperature} {s.Unit}" : $" {s.Unit}";
        PowerValue.Text = s == null ? "-" : $"{s.HeatingPower} W";
        TimerValue.Text = s?.Timer ?? "-";
        SupplyValue.Text = s == null ? "-" : $"{s.SupplyPower} W, {s.InputVoltage:0.0} V";
        FanValue.Text = s == null ? "-" : s.FanOn ? T("On", "Ligada") : T("Off", "Desligada");
        PlateValue.Text = s == null ? "-" : s.PlatformFault ? T("FAULT", "FALHA") : "OK";
        ModeValue.Text = s?.Mode switch
        {
            null => "-",
            Mode.Home => T("Home", "Início"),
            Mode.Reflow => T("Reflow: ", "Refusão: ") + new[] { "PH", "SK", "RF", "CL" }[s.Stage],
            Mode.ConstantTemperature => T("Constant ", "Constante ") + PresetNames[s.Stage],
            Mode.Settings => T("Settings", "Definições"),
            Mode.Repair => T("Repair: ", "Reparação: ") + RepairNames[s.Stage],
            _ => "?",
        };

        // The fourth preset only exists in repair mode, so it stays hidden until then.
        var repair = s?.Mode == Mode.Repair;
        foreach (var control in new Control[] { Preset4, PresetLabel4, PresetValue4, PresetUnit4, PresetWrite4 })
            control.IsVisible = repair;
        for (var i = 0; i < 4; i++)
        {
            _presetLabels[i].Text = (repair ? RepairNames : PresetNames)[i];
            _presetButtons[i].IsEnabled = s != null;
            _presetButtons[i].Classes.Set("accent", s is { HasPresets: true } && s.Stage == i);
        }
        CurrentTarget.IsEnabled = SetTarget.IsEnabled = s is { HasPresets: true };
        DeviceSettings.IsEnabled = ReflowSettings.IsEnabled = s != null;
        // Follow changes made elsewhere, but not while the user is typing a new value.
        if (s is { HasPresets: true } && targetChanged && !CurrentTarget.IsKeyboardFocusWithin)
            CurrentTarget.Value = s.TargetTemperature;

        if (s == null)
        {
            _alarm.Reset();
            for (var i = 0; i < 4; i++)
                _presetButtons[i].Content = PresetNames[i];
            return;
        }
        _history.Add(new Sample(DateTime.Now, s.Temperature, s.HasTarget ? s.TargetTemperature : null, s.HeatingPower, s.Unit));
        ClearChart.IsEnabled = true;
        Chart.InvalidateVisual();
        if (_alarm.Update(s) && WarnAtTarget.IsChecked == true)
            Alert(InfoBrush, T($"Target reached: {s.TargetTemperature} {s.Unit}.", $"Chegou à temperatura: {s.TargetTemperature} {s.Unit}."), 2);
    }

    private void AlertLost()
    {
        if (_status is { HasTarget: true } s)
            Alert(WarningBrush, T(
                $"Contact lost while heating to {s.TargetTemperature} {s.Unit}. The plate may still be on: go and check it.",
                $"Perdi o contacto com a placa a aquecer para {s.TargetTemperature} {s.Unit}. Pode continuar ligada: vai lá ver."), 5);
    }

    private void Alert(IBrush background, string text, int beeps)
    {
        AlertBar.Background = background;
        AlertText.Text = text;
        AlertBar.IsVisible = true;
        _ = Attention.CallAsync(this, beeps);
    }

    private void HideAlert() => AlertBar.IsVisible = false;

    private async Task LoadPresetsAsync(Hp20Client client, Status status)
    {
        var temperatures = await client.GetPresetsAsync();
        Resources["Unit"] = status.Unit;
        var range = Limits.Temperature(status.Fahrenheit);
        var names = status.Mode == Mode.Repair ? RepairNames : PresetNames;
        for (var i = 0; i < 4; i++)
        {
            _presetButtons[i].Content = $"{names[i]}\n{temperatures[i]} {status.Unit}";
            SetRange(_presetValues[i], range);
            _presetValues[i].Value = temperatures[i];
        }
        SetRange(CurrentTarget, range);
        if (status.HasPresets)
            CurrentTarget.Value = status.TargetTemperature;
    }

    /// <summary>Fills in the reflow table. Returns a warning if the device holds values the table cannot show.</summary>
    private async Task<string?> LoadReflowAsync(Hp20Client client, Status status)
    {
        return FillReflow(await client.GetReflowAsync(), status.Fahrenheit)
            ? T("The reflow profile in the HP20 has values outside the limits; the nearest ones are shown.",
                "O perfil de refusão do HP20 tem valores fora dos limites; aparecem os mais próximos.")
            : null;
    }

    /// <summary>Returns whether some value had to be moved into the allowed range.</summary>
    private bool FillReflow(ReflowProfile profile, bool fahrenheit)
    {
        var outside = false;
        for (var i = 0; i < 4; i++)
        {
            var (temperature, seconds) = profile.Stages[i];
            var range = Limits.ReflowTemperature(i, fahrenheit);
            var time = Limits.ReflowSeconds(i);
            outside |= !range.Contains(temperature) || !time.Contains(seconds);
            SetRange(_reflowTemperature[i], range);
            _reflowTemperature[i].Value = Math.Clamp(temperature, range.Min, range.Max);
            _reflowSeconds[i].Value = Math.Clamp(seconds, time.Min, time.Max);
        }
        return outside;
    }

    private ReflowProfile ReflowFromTable() => ReflowProfile.FromStages([.. Enumerable.Range(0, 4)
        .Select(i => new ReflowStage(Read(_reflowTemperature[i]), Read(_reflowSeconds[i])))]);

    private async Task SendAsync(Func<Hp20Client, Status, Task<string>> action)
    {
        if (_client is not { } client || _status is not { } status)
            return;
        try
        {
            Message.Text = await action(client, status);
        }
        catch (Exception e)
        {
            Message.Text = T("Failed: ", "Falhou: ") + Describe(e);
        }
    }

    private async Task SelectPresetAsync(int index)
    {
        if (_status is { HasPresets: false } && !await Dialog.ConfirmAsync(this, T(
                "The HP20 is not on a heating screen. Selecting a preset may start heating. Continue?",
                "O HP20 não está num ecrã de aquecimento. Escolher uma predefinição pode ligar o aquecimento. Continuar?")))
            return;
        await SendAsync(async (client, _) =>
        {
            await client.SelectPresetAsync(index);
            return T("Preset selected.", "Predefinição escolhida.");
        });
    }

    private Task WritePresetAsync(int index) => SendAsync(async (client, status) =>
    {
        var value = Read(_presetValues[index]);
        await client.SetPresetAsync(index, value, status.Fahrenheit);
        var stored = (await client.GetPresetsAsync())[index];
        await LoadPresetsAsync(client, status);
        return stored == value
            ? T("Temperature written and confirmed.", "Temperatura gravada e confirmada.")
            : T($"The HP20 kept {stored} {status.Unit}.", $"O HP20 ficou com {stored} {status.Unit}.");
    });

    private Task WriteReflowAsync() => SendAsync(async (client, status) =>
    {
        var profile = ReflowFromTable();
        await client.SetReflowAsync(profile, status.Fahrenheit);
        var stored = await client.GetReflowAsync();
        return stored == profile
            ? T("Reflow profile written and confirmed.", "Perfil de refusão gravado e confirmado.")
            : T("The HP20 did not keep the whole profile. Press Read to see it.",
                "O HP20 não guardou o perfil todo. Carrega em Ler para ver.");
    });

    private static string Describe(Exception e) => e is TimeoutException or OperationCanceledException
        ? T("no reply in time.", "não respondeu a tempo.") : e.Message;
}
