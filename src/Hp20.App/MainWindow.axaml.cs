using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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

    private sealed record DeviceItem(DiscoveredDevice Device)
    {
        public bool LooksRight => Device.Name.Contains("HP20", StringComparison.OrdinalIgnoreCase);
        public override string ToString() => Device.Rssi is { } rssi ? $"{Device.Name}  ({rssi} dBm)" : Device.Name;
    }

    private sealed record TimeWindowItem(int Seconds, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly IBluetooth _bluetooth;
    private readonly string _settingsPath;
    private readonly AppSettings _saved;
    private readonly History _history = new();
    private readonly TargetAlarm _alarm = new();
    private readonly ObservableCollection<DeviceItem> _devices = [];

    private readonly Button[] _presetButtons, _presetWrite;
    private readonly TextBlock[] _presetLabels;
    private readonly NumericUpDown[] _presetValues, _reflowTemperature, _reflowSeconds;

    private Hp20Client? _client;
    private CancellationTokenSource? _scan;
    private Status? _status;
    private bool _connecting;
    private bool _closing;
    // Connect without asking when the last HP20 shows up: at start and after losing it, not after a manual disconnect.
    private bool _autoConnect = true;
    // Set while the list of profiles is being rebuilt, when a selection is not the user's.
    private bool _refreshingProfiles;

    // Only for the XAML designer.
    public MainWindow() : this(new SimulatedBluetooth(), Path.Combine(Path.GetTempPath(), "hp20-designer.json")) { }

    public MainWindow(IBluetooth bluetooth, string settingsPath)
    {
        _bluetooth = bluetooth;
        _settingsPath = settingsPath;
        _saved = AppSettings.Load(settingsPath);
        InitializeComponent();

        _presetButtons = [Preset1, Preset2, Preset3, Preset4];
        _presetLabels = [PresetLabel1, PresetLabel2, PresetLabel3, PresetLabel4];
        _presetValues = [PresetValue1, PresetValue2, PresetValue3, PresetValue4];
        _presetWrite = [PresetWrite1, PresetWrite2, PresetWrite3, PresetWrite4];
        _reflowTemperature = [PreheatTemperature, SoakTemperature, ReflowTemperature, CoolingTemperature];
        _reflowSeconds = [PreheatSeconds, SoakSeconds, ReflowSeconds, CoolingSeconds];

        DeviceList.ItemsSource = _devices;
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
        RefreshProfiles(null);
        ShowStatus(null);
        UpdateConnection();
        Opened += (_, _) => _ = ScanAsync();
    }

    private void ConnectEvents()
    {
        DeviceList.SelectionChanged += (_, _) => UpdateConnection();
        ScanButton.Click += (_, _) =>
        {
            if (_scan != null) _scan.Cancel();
            else _ = ScanAsync();
        };
        ConnectButton.Click += async (_, _) =>
        {
            _autoConnect = false;
            if (_client != null) await DisconnectAsync(T("Disconnected.", "Ligação terminada."));
            else await ConnectAsync();
        };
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
            return T("Name written.", "Nome gravado.");
        });

        ReadReflow.Click += async (_, _) => await SendAsync(async (client, status) =>
            await LoadReflowAsync(client, status) ?? T("Reflow profile read.", "Perfil de refusão lido."));
        WriteReflow.Click += async (_, _) => await WriteReflowAsync();
        ProfileList.SelectionChanged += (_, _) => LoadProfile();
        SaveProfile.Click += async (_, _) => await SaveProfileAsync();
        DeleteProfile.Click += async (_, _) => await DeleteProfileAsync();

        TimeWindowItem[] windows = [new(60, "1 min"), new(300, "5 min"), new(900, "15 min"), new(0, T("All", "Tudo"))];
        TimeWindow.ItemsSource = windows;
        TimeWindow.SelectedItem = windows.First(w => w.Seconds == Chart.VisibleSeconds);
        TimeWindow.SelectionChanged += (_, _) =>
        {
            if (TimeWindow.SelectedItem is TimeWindowItem window)
                Chart.VisibleSeconds = window.Seconds;
            Chart.InvalidateVisual();
        };
        ShowPower.IsCheckedChanged += (_, _) =>
        {
            Chart.ShowPower = ShowPower.IsChecked == true;
            Chart.InvalidateVisual();
        };
        ClearChart.Click += (_, _) => { _history.Clear(); Chart.InvalidateVisual(); };
        ExportCsv.Click += async (_, _) => await ExportCsvAsync();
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
        _scan?.Cancel();
        await DisconnectAsync("");
        Close();
    }

    // ---- Number boxes ----

    private static void SetRange(NumericUpDown box, Core.Range range) => (box.Minimum, box.Maximum) = (range.Min, range.Max);

    /// <summary>An empty box must never turn into some default temperature.</summary>
    private static int Read(NumericUpDown box) => box.Value is { } value
        ? (int)Math.Round(value)
        : throw new Hp20Exception(T("there is an empty value.", "há um valor por preencher."));

    // ---- Profiles on this computer ----

    private void LoadProfile()
    {
        DeleteProfile.IsEnabled = ProfileList.SelectedItem != null;
        if (_refreshingProfiles || _status is not { } status || ProfileList.SelectedItem is not string name)
            return;
        FillReflow(_saved.Profiles[name].In(status.Fahrenheit), status.Fahrenheit);
        Message.Text = T("Profile loaded. Press Write to send it to the HP20.",
            "Perfil carregado. Carrega em Gravar para o enviar para o HP20.");
    }

    private async Task SaveProfileAsync()
    {
        if (_status is not { } status)
            return;
        SavedProfile profile;
        try
        {
            profile = new SavedProfile(status.Fahrenheit, [.. ReflowFromTable().Stages]);
        }
        catch (Hp20Exception e)
        {
            Message.Text = T("Failed: ", "Falhou: ") + e.Message;
            return;
        }
        var name = await Dialog.AskAsync(this, T("Name of the profile:", "Nome do perfil:"), ProfileList.SelectedItem as string ?? "");
        if (name == null || _saved.Profiles.ContainsKey(name) &&
            !await Dialog.ConfirmAsync(this, T($"Replace the profile \"{name}\"?", $"Substituir o perfil \"{name}\"?")))
            return;
        _saved.Profiles[name] = profile;
        SaveSettings(T("Profile saved on this computer.", "Perfil guardado neste computador."));
        RefreshProfiles(name);
    }

    private async Task DeleteProfileAsync()
    {
        if (ProfileList.SelectedItem is not string name ||
            !await Dialog.ConfirmAsync(this, T($"Delete the profile \"{name}\"?", $"Apagar o perfil \"{name}\"?")))
            return;
        _saved.Profiles.Remove(name);
        SaveSettings(T("Profile deleted.", "Perfil apagado."));
        RefreshProfiles(null);
    }

    private void RefreshProfiles(string? selected)
    {
        _refreshingProfiles = true;
        ProfileList.ItemsSource = _saved.Profiles.Keys.ToList();
        ProfileList.SelectedItem = selected;
        _refreshingProfiles = false;
        DeleteProfile.IsEnabled = selected != null;
    }

    private void SaveSettings(string done)
    {
        try
        {
            _saved.Save(_settingsPath);
            if (done.Length > 0)
                Message.Text = done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message.Text = T("Could not save the settings: ", "Não consegui guardar as definições: ") + e.Message;
        }
    }

    // ---- Connection ----

    private async Task ScanAsync()
    {
        using var scan = _scan = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _devices.Clear();
        Message.Text = T("Scanning…", "A procurar…");
        UpdateConnection();
        try
        {
            await _bluetooth.ScanAsync(d => Dispatcher.UIThread.Post(() => AddDevice(d)), scan.Token);
            if (_client == null && !_connecting)
                Message.Text = _devices.Count > 0
                    ? T("Choose the HP20 and press Connect.", "Escolhe o HP20 e carrega em Ligar.")
                    : T("Nothing found. Turn Bluetooth on in the HP20 and close the phone app.",
                        "Não encontrei nada. Liga o Bluetooth no HP20 e fecha a app do telemóvel.");
        }
        catch (Exception e)
        {
            Message.Text = e.Message;
        }
        finally
        {
            _scan = null;
            UpdateConnection();
        }
    }

    private void AddDevice(DiscoveredDevice device)
    {
        if (_devices.Any(d => d.Device.Id == device.Id))
            return;
        var item = new DeviceItem(device);
        _devices.Add(item);
        if (DeviceList.SelectedItem is not DeviceItem selected || item.LooksRight && !selected.LooksRight)
            DeviceList.SelectedItem = item;
        if (_autoConnect && device.Id == _saved.LastDevice && _client == null && !_connecting)
        {
            _autoConnect = false;
            DeviceList.SelectedItem = item;
            _ = ConnectAsync();
        }
    }

    private async Task ConnectAsync()
    {
        if (DeviceList.SelectedItem is not DeviceItem { Device: var device })
            return;
        _connecting = true;
        _scan?.Cancel();
        UpdateConnection();
        Message.Text = T("Connecting to ", "A ligar a ") + device.Name + "…";
        Hp20Client? client = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            client = new Hp20Client(await _bluetooth.ConnectAsync(device, timeout.Token));
            await client.IdentifyAsync();
            var opened = client;
            client.Disconnected += () => Dispatcher.UIThread.Post(async () =>
            {
                if (_client != opened)
                    return;
                AlertLost();
                await DisconnectAsync(T("Connection lost.", "Perdeu-se a ligação."));
                _autoConnect = true;
                _ = ScanAsync();
            });
            _client = client;
            HideAlert();
            _saved.LastDevice = device.Id;
            SaveSettings("");
            Message.Text = T("Connected to ", "Ligado a ") + device.Name + ".";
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
            _connecting = false;
            UpdateConnection();
        }
    }

    private async Task DisconnectAsync(string message)
    {
        if (_client is not { } client)
            return;
        _client = null;
        ShowStatus(null);
        UpdateConnection();
        Message.Text = message;
        try { await client.DisposeAsync(); }
        catch (Exception e) { Console.Error.WriteLine(e); }
    }

    private void UpdateConnection()
    {
        var idle = _client == null && !_connecting;
        ScanButton.Content = _scan != null ? T("Stop", "Parar") : T("Scan", "Procurar");
        ScanButton.IsEnabled = idle;
        DeviceList.IsEnabled = idle;
        ConnectButton.Content = _client != null ? T("Disconnect", "Terminar ligação") : T("Connect", "Ligar");
        ConnectButton.IsEnabled = _client != null || idle && DeviceList.SelectedItem != null;
    }

    // ---- Polling ----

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
        TemperatureValue.Text = s == null ? "--" : $"{s.Temperature} {s.Unit}";
        TargetValue.Text = s is { HasTarget: true } ? $"{s.TargetTemperature} {s.Unit}" : "-";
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
        }
        CurrentTarget.IsEnabled = SetTarget.IsEnabled = s is { HasPresets: true };
        Settings.IsEnabled = s != null;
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
        Chart.InvalidateVisual();
        if (_alarm.Update(s) && WarnAtTarget.IsChecked == true)
            Alert(InfoBrush, T($"Target reached: {s.TargetTemperature} {s.Unit}.", $"Chegou à temperatura: {s.TargetTemperature} {s.Unit}."), 2);
    }

    // ---- Alerts ----

    /// <summary>Losing sight of a plate that is still heating is worth more than a line at the bottom.</summary>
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

    // ---- Values from the device ----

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

    // ---- Commands ----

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

    private async Task ExportCsvAsync()
    {
        if (_history.Samples.Count == 0)
        {
            Message.Text = T("There is nothing to export yet.", "Ainda não há nada para exportar.");
            return;
        }
        // Take the data now: the chart keeps recording while the dialog is open.
        var csv = _history.ToCsv();
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("Export CSV", "Exportar CSV"),
                SuggestedFileName = $"hp20-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
                DefaultExtension = "csv",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }],
            });
            if (file == null)
                return;
            await using (var stream = await file.OpenWriteAsync())
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(true)))
                await writer.WriteAsync(csv);
            Message.Text = T("Saved to ", "Guardado em ") + (file.TryGetLocalPath() ?? file.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message.Text = T("Could not save: ", "Não consegui guardar: ") + e.Message;
        }
    }

    private static string Describe(Exception e) => e is TimeoutException or OperationCanceledException
        ? T("no reply in time.", "não respondeu a tempo.") : e.Message;
}
